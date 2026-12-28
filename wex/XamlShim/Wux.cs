// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The Windows.UI.Xaml members the XAML probe (tests/uwp/xaml/cx-probe) uses, implemented over Uno. Every other member
// of the generated interfaces logs "not implemented" and returns E_NOTIMPL.
using System.Runtime.InteropServices;
using global::Uno.UI.Hosting;
using Mux = Microsoft.UI.Xaml;
using UnoControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

static class Shim
{
    static long tokens;
    public static long Token() => Interlocked.Increment(ref tokens);
    public static readonly List<IntPtr> Kept = new();      /* native objects the framework holds (never released here) */

    /* the shim for a Uno object, made once: the generated class of the same name (Microsoft.UI.Xaml.X is
     * Windows.UI.Xaml.X, class UI_Xaml_X), or that of its nearest base that has one; null when there is none */
    public static ShimObject? TryFor(object uno)
    {
        if (Ccw.Wrapped(uno) is { } existing) return existing;
        var type = WinUi2.ShimOf(uno) ?? ShimType(uno.GetType());
        if (type == null) return null;
        return Ccw.Wrap(uno, () =>
        {
            var s = (ShimObject)Activator.CreateInstance(type)!;
            s.UnoObject = uno;
            return s;
        });
    }

    public static ShimObject For(object uno) =>
        TryFor(uno) ?? throw new NotSupportedException($"no shim class for {uno.GetType().FullName}");

    /* a class of the framework by its own name, not by a base class's */
    public static bool HasOwnClass(Type unoType) =>
        FindShimType(unoType) is { } found && unoType.FullName is { } n && found.Name.EndsWith(n[n.LastIndexOf('.')..].Replace('.', '_'), StringComparison.Ordinal);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Type?> shimTypes = new();

    static Type? ShimType(Type unoType) => shimTypes.GetOrAdd(unoType, t =>
    {
        var found = FindShimType(t);
        /* a Uno framework class served by its base's shim lacks its own interfaces (an application's cast to them
         * fails): logged once per class, to find the classes to generate */
        if (found != null && t.FullName is { } n && n.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) &&
            !found.Name.EndsWith(n[n.LastIndexOf('.')..].Replace('.', '_'), StringComparison.Ordinal))
            Ccw.Log($"shim of base class {found.Name} for {n}");
        return found;
    });

    static Type? FindShimType(Type? t)
    {
        const string prefix = "Microsoft.UI.Xaml.";
        const string composition = "Microsoft.UI.Composition.";
        /* the objects of Uno's text document (TextDocument.cs) */
        if (t == typeof(Microsoft.UI.Text.RichEditTextDocument)) return typeof(UI_Text_RichEditTextDocument);
        if (typeof(Microsoft.UI.Text.ITextSelection).IsAssignableFrom(t)) return typeof(TextSelectionShim);
        if (typeof(Microsoft.UI.Text.ITextRange).IsAssignableFrom(t)) return typeof(TextRangeShim);
        if (typeof(Microsoft.UI.Text.ITextCharacterFormat).IsAssignableFrom(t)) return typeof(TextCharacterFormatShim);
        if (typeof(Microsoft.UI.Text.ITextParagraphFormat).IsAssignableFrom(t)) return typeof(TextParagraphFormatShim);
        for (; t != null; t = t.BaseType)
        {
            var name = t.FullName ?? "";
            /* Uno's compositor objects are Windows.UI.Composition's (UI_Composition_X), handed out only through
             * ElementCompositionPreview: never activatable */
            if (name.StartsWith(composition, StringComparison.Ordinal) && !t.IsGenericType)
            {
                var shim = typeof(Shim).Assembly.GetType("XamlShim.Abi.UI_Composition_" + name[composition.Length..].Replace('.', '_'));
                if (shim != null && typeof(ShimObject).IsAssignableFrom(shim) && !shim.IsAbstract &&
                    !typeof(ShimFactory).IsAssignableFrom(shim))
                    return shim;
                continue;
            }
            /* Uno's Microsoft.UI.Input.PointerPoint (PointerRoutedEventArgs.GetCurrentPoint) is Windows.UI.Input's */
            if (name.StartsWith("Microsoft.UI.Input.", StringComparison.Ordinal) && !t.IsGenericType)
            {
                var shim = typeof(Shim).Assembly.GetType("XamlShim.Abi.UI_Input_" + name["Microsoft.UI.Input.".Length..].Replace('.', '_'));
                if (shim != null && typeof(ShimObject).IsAssignableFrom(shim) && !shim.IsAbstract &&
                    !typeof(ShimFactory).IsAssignableFrom(shim))
                    return shim;
                continue;
            }
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || t.IsGenericType) continue;
            /* Uno's classes are both Windows.UI.Xaml's and WinUI 2's (Microsoft.UI.Xaml.Controls.NavigationView):
             * the WinUI 2 shim when there is one, the Windows.UI.Xaml one otherwise */
            var rest = name[prefix.Length..].Replace('.', '_');
            foreach (var candidate in new[] { "XamlShim.Abi.Microsoft_UI_Xaml_" + rest, "XamlShim.Abi.UI_Xaml_" + rest })
            {
                var shim = typeof(Shim).Assembly.GetType(candidate);
                if (shim != null && typeof(ShimObject).IsAssignableFrom(shim) && !shim.IsAbstract &&
                    !typeof(ShimFactory).IsAssignableFrom(shim))
                    return shim;
            }
        }
        return null;
    }

    public static object? UnoOf(IntPtr p) => Ccw.Unwrap(p)?.UnoObject;

    /* invoke a delegate (IUnknown-based: Invoke is slot 3) with two IInspectable arguments. The delegate is held
     * for the call: a handler that removes itself from its event would otherwise be freed while it runs. */
    public static unsafe int Invoke(IntPtr handler, IntPtr sender, IntPtr args)
    {
        Ccw.ComAddRef(handler);
        try { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)(*(IntPtr**)handler)[3])(handler, sender, args); }
        finally { Ccw.ComRelease(handler); }
    }

    public static void Raise(IntPtr handler, ShimObject sender, ShimObject? args)
    {
        try
        {
            Ccw.Trace($"raise: sender {sender.RuntimeClassName} {Ccw.Describe(sender)}");
            var s = Ccw.Get(sender);
            var a = Ccw.GetDefault(args);
            Ccw.Trace($"raise to {handler:x}: sender {s:x} args {a:x}");
            int hr = Invoke(handler, s, a);
            Ccw.Trace($"handler returned {hr:x8}");
            if (hr < 0) Ccw.Log($"handler returned {hr:x8}");
            Ccw.ComRelease(s);
            if (a != IntPtr.Zero) Ccw.ComRelease(a);
        }
        catch (Exception e)
        {
            Ccw.Log($"raise failed: {e}");
        }
    }

    /* composable activation shared by the factories: new shim around uno, inner of outer when there is one */
    public static unsafe int Compose(ShimObject shim, IntPtr outer, IntPtr* inner, IntPtr* result)
    {
        /* one shim per Uno object: register the factory-made shim so Shim.For finds it */
        if (shim.UnoObject != null) Ccw.Wrap(shim.UnoObject, () => shim);
        var (i, instance) = Ccw.Compose(shim, outer);
        if (inner != null) *inner = i;
        Ccw.Trace($"compose {shim.RuntimeClassName}: {Ccw.Describe(shim)}");
        /* the framework keeps the application's objects alive (Application.Current, elements in the tree): the
         * experiment holds one reference on every outer object for good; lifetime tracking comes later */
        if (outer != IntPtr.Zero) { Ccw.ComAddRef(outer); lock (Kept) Kept.Add(outer); }
        *result = outer == IntPtr.Zero ? Ccw.GetDefault(shim) : instance;
        /* without an outer object too there is an inner one, the object itself: C#/WinRT's constructors release it whether
         * the class is derived from or not, and Marshal.Release throws for a null pointer (BXAML-84) */
        if (outer == IntPtr.Zero && inner != null && *inner == IntPtr.Zero && *result != IntPtr.Zero)
        {
            Ccw.ComAddRef(*result);
            *inner = *result;
        }
        if (outer == IntPtr.Zero && instance != IntPtr.Zero) Ccw.ComRelease(instance);
        return 0;
    }
}

// ---- Application ----

public unsafe partial class UI_Xaml_Application
{
    public static UI_Xaml_Application? Current;

    /* Application.Suspending and Resuming: the application's handlers, raised from CoreApplication's events with
     * their sender and arguments as received (on Windows the sender is not the Application either) */
    static readonly List<(long Token, IntPtr Handler)> suspending = new(), resuming = new();

    static int AddHandler(List<(long Token, IntPtr Handler)> handlers, IntPtr handler, long* token)
    {
        if (handler == IntPtr.Zero) return unchecked((int)0x80070057);   /* E_INVALIDARG */
        Ccw.ComAddRef(handler);
        *token = Shim.Token();
        lock (handlers) handlers.Add((*token, handler));
        return 0;
    }

    /* as on Windows: removing a handler that is not there is no error */
    static int RemoveHandler(List<(long Token, IntPtr Handler)> handlers, long token)
    {
        IntPtr handler = IntPtr.Zero;
        lock (handlers)
        {
            int i = handlers.FindIndex(h => h.Token == token);
            if (i >= 0) { handler = handlers[i].Handler; handlers.RemoveAt(i); }
        }
        if (handler != IntPtr.Zero) Ccw.ComRelease(handler);
        return 0;
    }

    int IUI_Xaml_IApplication_Abi.add_Suspending(IntPtr handler, long* token) => AddHandler(suspending, handler, token);
    int IUI_Xaml_IApplication_Abi.remove_Suspending(long token) => RemoveHandler(suspending, token);
    int IUI_Xaml_IApplication_Abi.add_Resuming(IntPtr handler, long* token) => AddHandler(resuming, handler, token);
    int IUI_Xaml_IApplication_Abi.remove_Resuming(long token) => RemoveHandler(resuming, token);

    public static void RaiseSuspending(IntPtr sender, IntPtr args) => Raise(suspending, sender, args, "Suspending");
    public static void RaiseResuming(IntPtr sender, IntPtr args) => Raise(resuming, sender, args, "Resuming");

    static void Raise(List<(long Token, IntPtr Handler)> handlers, IntPtr sender, IntPtr args, string name)
    {
        IntPtr[] list;
        /* each is held until it was called: one handler may remove another */
        lock (handlers)
        {
            list = handlers.Select(h => h.Handler).ToArray();
            foreach (var h in list) Ccw.ComAddRef(h);
        }
        Ccw.Log($"{name} to {list.Length} handlers");
        foreach (var h in list)
        {
            try
            {
                int hr = Shim.Invoke(h, sender, args);
                if (hr < 0) Ccw.Log($"{name} handler returned {hr:x8}");
            }
            finally { Ccw.ComRelease(h); }
        }
    }

    /* Application.Resources: on Windows the framework loads them from App.xaml after App is constructed and before
     * OnLaunched, and reading them earlier (in App's constructor) fails with E_UNEXPECTED. They are a dictionary of
     * their own, merged into the Uno host's resources so that the framework's lookups find them. */
    Mux.ResourceDictionary? resources;

    public void SetResources(Mux.ResourceDictionary? value)
    {
        var host = Mux.Application.Current.Resources.MergedDictionaries;
        if (resources != null) host.Remove(resources);
        resources = value;
        if (value != null) host.Add(value);
    }

    int IUI_Xaml_IApplication_Abi.get_Resources(IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (resources == null) return unchecked((int)0x8000FFFF);
        *result = Ccw.Get(Shim.For(resources), Iids.UI_Xaml_IResourceDictionary);
        return 0;
    }

    int IUI_Xaml_IApplication_Abi.put_Resources(IntPtr value)
    {
        if (resources == null) return unchecked((int)0x8000FFFF);
        if (Shim.UnoOf(value) is not Mux.ResourceDictionary d) return unchecked((int)0x80070057);
        SetResources(d);
        return 0;
    }

    int IUI_Xaml_IApplication_Abi.Exit()
    {
        Ccw.Log("Application.Exit");
        Mux.Application.Current.Exit();
        CoreWindowHost.QuitCoreDispatcherLoop();
        return 0;
    }
}

public unsafe partial class UI_Xaml_Application_Factory
{
    int IUI_Xaml_IApplicationFactory_Abi.CreateInstance(IntPtr outer, IntPtr* inner, IntPtr* result)
    {
        var app = new UI_Xaml_Application();
        UI_Xaml_Application.Current = app;
        Ccw.Log($"Application created, outer {(outer != IntPtr.Zero ? "yes" : "no")}");
        return Shim.Compose(app, outer, inner, result);
    }

    int IUI_Xaml_IApplicationStatics_Abi.get_Current(IntPtr* result)
    {
        *result = Ccw.GetDefault(UI_Xaml_Application.Current);
        return 0;
    }

    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, Guid* iid, IntPtr* factory);

    /* as on Windows: CoreApplication.Run with the shim's view source; the view's Run runs the Uno host on the view's
     * thread. Without a CoreApplication (Run refused: not packaged, wrong apartment), the host runs on a thread of its
     * own as before. */
    /* XAMLSHIM_RENDER=software|opengl|vulkan forces Uno's rendering backend (diagnostics); unset, Uno negotiates */
    internal static void ChooseRenderer(global::Uno.UI.Hosting.Win32HostBuilder b)
    {
        var forced = Environment.GetEnvironmentVariable("XAMLSHIM_RENDER")?.ToLowerInvariant() switch
        {
            "software" => global::Uno.UI.Hosting.Win32RenderingBackend.Software,
            "opengl" => global::Uno.UI.Hosting.Win32RenderingBackend.OpenGL,
            "vulkan" => global::Uno.UI.Hosting.Win32RenderingBackend.Vulkan,
            _ => (global::Uno.UI.Hosting.Win32RenderingBackend?)null,
        };
        if (forced is { } f) { b.ForceRenderingBackend(f); Ccw.Log($"rendering backend forced: {f}"); }
    }

    int IUI_Xaml_IApplicationStatics_Abi.Start(IntPtr callback)
    {
        Ccw.Log("Application.Start");
        Islands.startedByApplicationStart = true;
        Ccw.ComAddRef(callback);
        int status = 0;
        void RunHost()
        {
            try
            {
                CoreWindowHost.MatchDpiAwareness();
                XamlShim.UnoHostApp.Launched = () => Launch(callback);
                XamlShim.UnoLog.Hook();
                var host = global::Uno.UI.Hosting.UnoPlatformHostBuilder.Create()
                    .App(() => new XamlShim.UnoHostApp())
                    .FontProvider(FamilyListFonts.Create())
                    .UseWin32(ChooseRenderer)
                    .Build();
                host.Run();
                Ccw.Log("Uno host returned");
            }
            catch (Exception e)
            {
                Ccw.Log($"Uno host failed: {e}");
                status = unchecked((int)0x80004005);
            }
        }

        var name = HString.Create("Windows.ApplicationModel.Core.CoreApplication");
        var iid = Iids.ApplicationModel_Core_ICoreApplication;
        IntPtr core;
        int hr = RoGetActivationFactory(name, &iid, &core);
        HString.Delete(name);
        if (hr >= 0)
        {
            /* CoreApplication.Suspending and Resuming (EventHandler<SuspendingEventArgs>, EventHandler<Object>) to
             * Application.Suspending and Resuming */
            const string eventHandler = "pinterface({9de1c535-6ae1-11e0-84e1-18a905bcc53f};";
            var suspendIid = PInterface.Iid(eventHandler + "rc(Windows.ApplicationModel.SuspendingEventArgs;" +
                                            PInterface.Sig(Iids.ApplicationModel_ISuspendingEventArgs) + "))");
            var resumeIid = PInterface.Iid(eventHandler + "cinterface(IInspectable))");
            var s = Ccw.Get(new NativeDelegate(suspendIid, UI_Xaml_Application.RaiseSuspending), suspendIid);
            var r = Ccw.Get(new NativeDelegate(resumeIid, UI_Xaml_Application.RaiseResuming), resumeIid);
            long token;
            int hs = ApplicationModel_Core_ICoreApplication_Call.add_Suspending(core, s, &token);
            int hres = ApplicationModel_Core_ICoreApplication_Call.add_Resuming(core, r, &token);
            Ccw.Log($"CoreApplication.Suspending {suspendIid} {hs:x8}, Resuming {resumeIid} {hres:x8}");
            Ccw.ComRelease(s);
            Ccw.ComRelease(r);
            UI_Xaml_Application.WatchBackground(core);

            var source = Ccw.GetDefault(new FrameworkViewSource(RunHost));
            hr = ApplicationModel_Core_ICoreApplication_Call.Run(core, source);   /* ends the process when the view ends */
            Ccw.Log($"CoreApplication.Run returned {hr:x8}");
            Ccw.ComRelease(source);
            Ccw.ComRelease(core);
            if (hr >= 0) return status;
        }
        Ccw.Log($"no CoreApplication view ({hr:x8}): the Uno host runs on a thread of its own");
        var thread = new Thread(RunHost);
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return status;
    }

    /* on the UI thread, once Uno has launched: the application's callback creates App, then OnLaunched with the
     * launch arguments of the CoreApplication view (or a stand-in without one) */
    static void Launch(IntPtr callback)
    {
        /* every way out settles the app service activations that came while App did not exist: delivered when App
         * exists (after OnLaunched, or instead of it in a process started for an app service), failed when it does not;
         * the thread that raised one waits for it, and the app service task with it */
        try { LaunchApplication(callback); }
        finally { BackgroundActivation.LaunchEnded(); UI_Xaml_Application.Launched(); }
    }

    static void LaunchApplication(IntPtr callback)
    {
        CoreWindowHost.EnterCoreDispatcherLoop();   /* queued: runs once this launch has returned */
        int hr = UI_Xaml_ApplicationInitializationCallback_Call.Invoke(callback, IntPtr.Zero);
        Ccw.Log($"initialization callback {hr:x8}");
        if (hr < 0 && UI_Xaml_Application.Current != null)
        {
            /* the callback failed after the composed Application was created (App's constructor threw once the base
             * object existed): its outer object is gone, so it is no application to call */
            Ccw.Log("the initialization callback failed: the Application it created is dropped");
            UI_Xaml_Application.Current = null;
        }
        var app = UI_Xaml_Application.Current;
        if (app == null) { Ccw.Log("no Application was created"); return; }
        try { app.SetResources(XbfLoader.LoadApplicationResources()); }
        catch (Exception e) { Ccw.Log($"application resources failed: {e}"); app.SetResources(new Mux.ResourceDictionary()); }
        if (BackgroundActivation.StartedForBackground)
        {
            /* started for an app service: no OnLaunched (as on Windows), the pending OnBackgroundActivated instead */
            Ccw.Log("started for an app service: no launch");
            return;
        }
        /* opened with a link: OnActivated in the place of OnLaunched */
        if (UI_Xaml_Application.IsOther(FrameworkView.LaunchArgs)) { app.Activate(FrameworkView.LaunchArgs); return; }
        IntPtr a;
        if (FrameworkView.LaunchArgs == IntPtr.Zero ||
            Ccw.QueryInterface(FrameworkView.LaunchArgs, Iids.ApplicationModel_Activation_ILaunchActivatedEventArgs, out a) < 0)
            a = Ccw.GetDefault(new ApplicationModel_Activation_LaunchActivatedEventArgs());
        var overrides = Ccw.Get(app, Iids.UI_Xaml_IApplicationOverrides);
        hr = UI_Xaml_IApplicationOverrides_Call.OnLaunched(overrides, a);
        Ccw.Log($"OnLaunched {hr:x8}");
        Ccw.ComRelease(a);
        Ccw.ComRelease(overrides);
    }

    int IUI_Xaml_IApplicationStatics_Abi.LoadComponent(IntPtr component, IntPtr uri) =>
        XbfLoader.Load(component, uri);

    int IUI_Xaml_IApplicationStatics_Abi.LoadComponentWithResourceLocation(IntPtr component, IntPtr uri, int location) =>
        XbfLoader.Load(component, uri);
}

public unsafe partial class ApplicationModel_Activation_LaunchActivatedEventArgs
{
    int IApplicationModel_Activation_ILaunchActivatedEventArgs_Abi.get_Arguments(IntPtr* result)
    {
        *result = IntPtr.Zero;   /* the empty HSTRING */
        return 0;
    }
}

// ---- Window ----

public unsafe partial class UI_Xaml_Window
{
    public Mux.Window? UnoWindow;

    /* the calling thread's window, as Windows has it (Window.Current, one thread per view): XamlShim has one view, so it
       is the Uno host's window, the one Window.Current gives; FocusManager.GetFocusedElement() and a dialog are about it */
    internal static Mux.Window? Current => XamlShim.UnoHostApp.MainWindow;

    /* a window's root: its content's, or before it has any the one Uno made for the window */
    internal static Mux.XamlRoot? RootOf(Mux.Window? window) => window?.Content?.XamlRoot ?? window?.RootElement?.XamlRoot;

    int IUI_Xaml_IWindow_Abi.put_Content(IntPtr value)
    {
        UnoWindow!.Content = Shim.UnoOf(value) as Mux.UIElement;
        Ccw.Log($"Window.Content = {UnoWindow.Content?.GetType().Name ?? "null"}");
        TitleBarHost.Refresh();
        return 0;
    }

    /* the CoreWindow's: Uno knows nothing of the window around its own */
    int IUI_Xaml_IWindow_Abi.get_Bounds(Foundation_Rect* result)
    {
        if (FrameworkView.CoreWindow != IntPtr.Zero) return UI_Core_ICoreWindow_Call.get_Bounds(FrameworkView.CoreWindow, result);
        *result = Reflect.GetStruct<Foundation_Rect>(this, "Bounds");
        return 0;
    }

    int IUI_Xaml_IWindow_Abi.get_Content(IntPtr* result)
    {
        var content = UnoWindow?.Content;
        *result = content != null ? Ccw.Get(Shim.For(content), Iids.UI_Xaml_IUIElement) : IntPtr.Zero;
        return 0;
    }

    /* Window.SetTitleBar: the element that moves the window when the view is extended into the title bar */
    int IUI_Xaml_IWindow2_Abi.SetTitleBar(IntPtr value)
    {
        TitleBarHost.Element = Shim.UnoOf(value) as Mux.UIElement;
        Ccw.Log($"Window.SetTitleBar {TitleBarHost.Element?.GetType().Name ?? "null"}");
        return 0;
    }

    /* the view's CoreWindow and its CoreDispatcher (Wine's twinapi.appcore), as on Windows; on a XAML Islands thread
     * the thread's hidden CoreWindow (as on Windows 11); null without either */
    static IntPtr CurrentCoreWindow => FrameworkView.CoreWindow != IntPtr.Zero ? FrameworkView.CoreWindow : Islands.CoreWindow;

    int IUI_Xaml_IWindow_Abi.get_CoreWindow(IntPtr* result)
    {
        *result = CurrentCoreWindow;
        if (*result != IntPtr.Zero) Ccw.ComAddRef(*result);
        return 0;
    }

    int IUI_Xaml_IWindow_Abi.get_Dispatcher(IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (CurrentCoreWindow == IntPtr.Zero) return 0;
        return UI_Core_ICoreWindow_Call.get_Dispatcher(CurrentCoreWindow, result);
    }

    /* Activated, Closed, SizeChanged and VisibilityChanged: the CoreWindow's events of the same names (their arguments
     * are the CoreWindow's), raised with this window as the sender; without a CoreWindow they are never raised */
    static readonly Guid activatedHandler = new("26a73b35-a7f9-52db-88d6-15726deb2523");   /* TypedEventHandler<CoreWindow, WindowActivatedEventArgs> */
    static readonly Guid closedHandler = new("d08e4f66-3457-57f2-ba0c-cb347133bd15");      /* TypedEventHandler<CoreWindow, CoreWindowEventArgs> */
    static readonly Guid sizeChangedHandler = new("318dbb67-4089-5690-9040-1d454fb2f686"); /* TypedEventHandler<CoreWindow, WindowSizeChangedEventArgs> */
    static readonly Guid visibilityHandler = new("14b7f692-5583-52a1-aa42-fc1843c0f748");  /* TypedEventHandler<CoreWindow, VisibilityChangedEventArgs> */
    static readonly System.Collections.Concurrent.ConcurrentDictionary<long, HeldHandler> relayed = new();

    int Relay(IntPtr handler, Guid iid, delegate*<IntPtr, IntPtr, long*, int> add, long* token)
    {
        if (handler == IntPtr.Zero) return unchecked((int)0x80070057);   /* E_INVALIDARG */
        if (FrameworkView.CoreWindow == IntPtr.Zero) { *token = Shim.Token(); return 0; }
        var held = new HeldHandler(handler);
        var relay = new NativeDelegate(iid, (sender, args) =>
        {
            var h = held.Take();
            if (h == IntPtr.Zero) return;
            var self = Ccw.Get(this);
            try { int hr = Shim.Invoke(h, self, args); if (hr < 0) Ccw.Log($"Window event handler returned {hr:x8}"); }
            finally { Ccw.ComRelease(self); Ccw.ComRelease(h); }
        });
        var r = Ccw.Get(relay, iid);
        int result = add(FrameworkView.CoreWindow, r, token);
        Ccw.ComRelease(r);
        if (result < 0) held.Remove();
        else relayed[*token] = held;
        return result;
    }

    int Unrelay(long token, delegate*<IntPtr, long, int> remove)
    {
        if (!relayed.TryRemove(token, out var handler)) return 0;
        handler.Remove();
        return FrameworkView.CoreWindow == IntPtr.Zero ? 0 : remove(FrameworkView.CoreWindow, token);
    }

    int IUI_Xaml_IWindow_Abi.add_Activated(IntPtr handler, long* token) => Relay(handler, activatedHandler, &UI_Core_ICoreWindow_Call.add_Activated, token);
    int IUI_Xaml_IWindow_Abi.remove_Activated(long token) => Unrelay(token, &UI_Core_ICoreWindow_Call.remove_Activated);
    int IUI_Xaml_IWindow_Abi.add_Closed(IntPtr handler, long* token) => Relay(handler, closedHandler, &UI_Core_ICoreWindow_Call.add_Closed, token);
    int IUI_Xaml_IWindow_Abi.remove_Closed(long token) => Unrelay(token, &UI_Core_ICoreWindow_Call.remove_Closed);
    int IUI_Xaml_IWindow_Abi.add_SizeChanged(IntPtr handler, long* token) => Relay(handler, sizeChangedHandler, &UI_Core_ICoreWindow_Call.add_SizeChanged, token);
    int IUI_Xaml_IWindow_Abi.remove_SizeChanged(long token) => Unrelay(token, &UI_Core_ICoreWindow_Call.remove_SizeChanged);
    int IUI_Xaml_IWindow_Abi.add_VisibilityChanged(IntPtr handler, long* token) => Relay(handler, visibilityHandler, &UI_Core_ICoreWindow_Call.add_VisibilityChanged, token);
    int IUI_Xaml_IWindow_Abi.remove_VisibilityChanged(long token) => Unrelay(token, &UI_Core_ICoreWindow_Call.remove_VisibilityChanged);

    int IUI_Xaml_IWindow_Abi.Activate()
    {
        /* the first layout already at the CoreWindow's size, as on Windows: place Uno's window before it is shown */
        bool placed = FrameworkView.CoreHwnd != IntPtr.Zero && CoreWindowHost.Embed();
        UnoWindow!.Activate();
        Ccw.Log($"Window.Activate (placed before: {placed})");
        StartFocus.After(UnoWindow);
        /* place Uno's window in the CoreWindow as soon as it exists (a few tries: Uno makes it asynchronously) */
        if (FrameworkView.CoreHwnd != IntPtr.Zero && !placed && !CoreWindowHost.Embed())
        {
            int tries = 0;
            var embed = new Mux.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            embed.Tick += (s, e) =>
            {
                if (CoreWindowHost.Embed() || ++tries == 40) embed.Stop();
                if (tries == 40) Ccw.Log("Uno's window was not found: it stays a window of its own");
            };
            embed.Start();
        }
        if (!Ccw.Tracing) return 0;
        static string FreeMeasure(Microsoft.UI.Xaml.Controls.TextBlock t)
        {
            var copy = new Microsoft.UI.Xaml.Controls.TextBlock { Text = t.Text, FontSize = t.FontSize, FontFamily = t.FontFamily, FontWeight = t.FontWeight };
            copy.Measure(new Windows.Foundation.Size(1000, 1000));
            return $"{copy.DesiredSize.Width:0.#}x{copy.DesiredSize.Height:0.#}";
        }
        static string FontMetrics(Microsoft.UI.Xaml.Controls.TextBlock t)
        {
            try
            {
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                var details = typeof(Microsoft.UI.Xaml.Controls.TextBlock).GetMethod("GetDefaultFontDetails", all)!.Invoke(t, null)!;
                var handle = details.GetType().GetProperty("FontHandle", all)!.GetValue(details)!;
                float P(string n) => Convert.ToSingle(handle.GetType().GetProperty(n, all)!.GetValue(handle), System.Globalization.CultureInfo.InvariantCulture);
                return $"{handle.GetType().Name} asc {P("Ascent"):0.#} desc {P("Descent"):0.#} cap {P("CapHeight"):0.#}";
            }
            catch (Exception e) { return "?" + e.GetType().Name; }
        }
        static string StyleChain(Mux.Style? s)
        {
            var parts = new List<string>();
            for (var depth = 0; s != null && depth < 8; s = s.BasedOn, depth++)
            {
                var names = s.Setters.OfType<Mux.Setter>().Select(x =>
                        x.Property == Microsoft.UI.Xaml.Controls.Control.FontSizeProperty ? "FontSize" :
                        x.Property == Microsoft.UI.Xaml.Controls.Control.FontFamilyProperty ? "FontFamily" :
                        x.Property == Microsoft.UI.Xaml.Controls.Control.PaddingProperty ? "Padding" :
                        x.Property == Microsoft.UI.Xaml.Controls.Control.TemplateProperty ? "Template" : null)
                    .Where(n => n != null);
                parts.Add($"{s.Setters.Count}{(s.IsSealed ? "s" : "")}[{string.Join(",", names)}]");
            }
            return parts.Count == 0 ? "none" : string.Join(">", parts);
        }
        static string Short(object? v) => v switch
        {
            null => "null",
            string s => "'" + (s.Length > 20 ? s[..20] + "..." : s) + "'",
            Mux.Media.SolidColorBrush b => $"#{b.Color.A:X2}{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" + (b.Opacity < 1 ? $"@{b.Opacity:0.##}" : ""),
            _ => v.GetType().Name is var n && v.ToString() is { } t && t != v.GetType().FullName ? (t.Length > 20 ? t[..20] : t) : v.GetType().Name,
        };
        /* what decides whether a click hits it: no background at all, the place in the stack, switched off */
        static string HitFacts(Mux.FrameworkElement fe)
        {
            var z = Microsoft.UI.Xaml.Controls.Canvas.GetZIndex(fe);
            object? background = fe switch
            {
                Microsoft.UI.Xaml.Controls.Control c => c.Background,
                Microsoft.UI.Xaml.Controls.Panel p => p.Background,
                Microsoft.UI.Xaml.Controls.Border b => b.Background,
                Microsoft.UI.Xaml.Controls.ContentPresenter cp => cp.Background,
                _ => fe,
            };
            return (background == null ? " bg none" : background is Mux.Media.Brush ? $" bg {Short(background)}" : "") + (z != 0 ? $" z {z}" : "") + (fe.IsHitTestVisible ? "" : " no hit test");
        }
        /* the tree once the application's first view is up (its content is navigated to after OnLaunched) */
        var timer = new Mux.DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        var lateDone = false;
        timer.Tick += (s, e) =>
        {
            timer.Stop();
            void Walk(Mux.DependencyObject o, int depth)
            {
                if (o is Mux.FrameworkElement fe)
                    Ccw.Log($"tree {new string(' ', depth * 2)}{fe.GetType().Name}" + (string.IsNullOrEmpty(fe.Name) ? "" : $" {fe.Name}") +
                            $" {fe.ActualWidth:0}x{fe.ActualHeight:0}" +
                            (fe.ActualHeight - Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetAvailableSize(fe).Height > 2 ? $" STALE avail {Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetAvailableSize(fe)} desired {fe.DesiredSize}" : "") + (fe.Visibility != Mux.Visibility.Visible ? " collapsed" : "") +
                            (fe.Opacity < 1 ? $" opacity {fe.Opacity:0.##}" : "") + (fe.IsLoaded ? "" : " not loaded") +
                            HitFacts(fe) +
                            (fe is Microsoft.UI.Xaml.Controls.Expander ex ? $" header {ex.Header?.GetType().FullName ?? "null"} template {(ex.Template != null ? "set" : "none")}" : "") +
                            (fe is Microsoft.UI.Xaml.Controls.Control ctl && !ctl.IsEnabled ? " disabled" : "") +
                            (fe is Microsoft.UI.Xaml.Controls.TextBlock tb ? $" text '{tb.Text}' size {tb.FontSize} font {tb.FontFamily?.Source} fg {Short(tb.Foreground)} weight {tb.FontWeight.Weight} stretch {tb.FontStretch} bounds {tb.TextLineBounds} lh {tb.LineHeight} lss {tb.LineStackingStrategy} maxl {tb.MaxLines} desired {tb.DesiredSize.Width:0.#}x{tb.DesiredSize.Height:0.#} opacity {tb.Opacity} metrics {FontMetrics(tb)} free {FreeMeasure(tb)} slot {Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(tb)} avail {Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetAvailableSize(tb)} margin {tb.Margin} pad {tb.Padding} va {tb.VerticalAlignment} h {tb.Height} maxh {tb.MaxHeight} wrap {tb.TextWrapping} trim {tb.TextTrimming}" +
                                (tb.GetBindingExpression(Microsoft.UI.Xaml.Controls.TextBlock.TextProperty) is { } be
                                    ? $" bound {be.ParentBinding?.Path?.Path} source {be.DataItem?.GetType().Name ?? "null"}" +
                                      $" relative {be.ParentBinding?.RelativeSource?.Mode}" : "") : "") +
                            /* the values of the properties the application registered for this element's type */
                            string.Concat(DependencyProperties.Registered.Where(r => r.Key.Owner.IsInstanceOfType(fe))
                                .Select(r => $" {r.Key.Name}={Short(fe.GetValue(r.Value))}")) +
                            (fe is Microsoft.UI.Xaml.Controls.ContentControl cc0 ? $" content {(cc0.Content is string words ? $"'{words}'" : cc0.Content?.GetType().Name ?? "null")}" :
                             fe is Microsoft.UI.Xaml.Controls.ContentPresenter cp0 ? $" content {cp0.Content?.GetType().Name ?? "null"} cppad {cp0.Padding} bt {cp0.BorderThickness} margin {cp0.Margin} cr {cp0.CornerRadius} desired {cp0.DesiredSize} avail {Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetAvailableSize(cp0)} cpva {cp0.VerticalContentAlignment} bounds {cp0.TextLineBounds}" : "") +
                            /* a button's style chain: setters per level and which of the font/padding/template it sets */
                            (fe is Microsoft.UI.Xaml.Controls.Button btn
                                ? $" font {btn.FontSize} {btn.FontFamily?.Source} padding {btn.Padding} chain {StyleChain(btn.Style)}" : "") +
                            /* what sizes a control that came out flat */
                            (fe is Microsoft.UI.Xaml.Controls.Control c && fe.ActualHeight == 0 && fe.Visibility == Mux.Visibility.Visible
                                ? $" [style {(c.Style != null ? "set" : "none")} template {(c.Template != null ? "set" : "none")} " +
                                  $"h {c.Height} min {c.MinHeight} max {c.MaxHeight} v {c.VerticalAlignment} margin {c.Margin} " +
                                  $"padding {c.Padding} font {c.FontSize} desired {c.DesiredSize}]" : ""));
                if (depth > 40) return;
                int n = Mux.Media.VisualTreeHelper.GetChildrenCount(o);
                for (int i = 0; i < n; i++) Walk(Mux.Media.VisualTreeHelper.GetChild(o, i), depth + 1);
                if (n == 0 && o is Microsoft.UI.Xaml.Controls.Primitives.Popup { Child: { } popupChild }) Walk(popupChild, depth + 1);
            }
            Ccw.Log($"window bounds {UnoWindow.Bounds}");
            for (var p = UnoWindow.Content != null ? Mux.Media.VisualTreeHelper.GetParent(UnoWindow.Content) : null; p != null;
                 p = Mux.Media.VisualTreeHelper.GetParent(p))
                if (p is Mux.FrameworkElement a)
                    Ccw.Log($"ancestor {a.GetType().FullName} {a.ActualWidth:0}x{a.ActualHeight:0} h {a.HorizontalAlignment} " +
                            $"style {(a.Style != null ? "set" : "none")} " +
                            (a is Microsoft.UI.Xaml.Controls.ContentControl cc ? $"hca {cc.HorizontalContentAlignment}" :
                             a is Microsoft.UI.Xaml.Controls.ContentPresenter cp ? $"hca {cp.HorizontalContentAlignment}" : ""));
            if (UnoWindow.Content != null) Walk(UnoWindow.Content, 0);
            if (Environment.GetEnvironmentVariable("XAMLSHIM_VISUALS") == "1") UI_Xaml_Hosting_ElementCompositionPreview_Factory.DumpChildVisuals();
            if (Environment.GetEnvironmentVariable("XAMLSHIM_INK") is { Length: > 0 } ink && UnoWindow.Content != null) { Ink(UnoWindow.Content, ink); ThemeKeys("DefaultTextForegroundThemeBrush", "SystemBaseHighColor"); }
            if (!lateDone && Environment.GetEnvironmentVariable("XAMLSHIM_FRAMES") == "1") LogFrames();
            /* XAMLSHIM_LATE_TREE=<seconds>: the tree once more that long after the first (with INPUT, to see what typing changed) */
            if (!lateDone && int.TryParse(Environment.GetEnvironmentVariable("XAMLSHIM_LATE_TREE"), out var late) && late > 0)
            {
                lateDone = true;
                Ccw.Log("tree again");
                timer.Interval = TimeSpan.FromSeconds(late);
                timer.Start();
            }
        };
        timer.Start();
        return 0;
    }
}

public unsafe partial class UI_Xaml_Window
{
    /* with XAMLSHIM_INK: which dictionary of the application has these keys for which theme, and what a lookup gives for each */
    static void ThemeKeys(params string[] keys)
    {
        static string Say(object? v) => v switch { Mux.Media.SolidColorBrush s => $"brush {s.Color}", Windows.UI.Color c => $"colour {c}", null => "null", _ => v.GetType().Name };
        void In(Mux.ResourceDictionary d, string path)
        {
            /* what the dictionary holds itself: its answers count the merged ones and the system's too */
            foreach (var key in keys)
                if (d.Keys.Any(k => k is string s && s == key)) Ccw.Log($"keys {path} {d.Source} {key} = {Say(d[key])}");
            for (int i = 0; i < d.MergedDictionaries.Count; i++) In(d.MergedDictionaries[i], $"{path}.{i}");
            foreach (var theme in d.ThemeDictionaries.Keys.ToArray()) if (d.ThemeDictionaries[theme] is Mux.ResourceDictionary t) In(t, $"{path} {d.Source}[{theme}]");
        }
        In(Mux.Application.Current.Resources, "app");
        var core = Uno.UI.Xaml.Core.CoreServices.Instance;
        var was = core.GetRequestedThemeForSubTree();
        foreach (var theme in new[] { Mux.Theme.Light, Mux.Theme.Dark })
        {
            core.SetRequestedThemeForSubTree(theme);
            foreach (var key in keys) Ccw.Log($"keys lookup {theme} {key} = {Say(core.LookupThemeResource(key))}");
            foreach (var key in keys)
                for (int i = 0; i < Mux.Application.Current.Resources.MergedDictionaries.Count; i++)
                    if (Mux.Application.Current.Resources.MergedDictionaries[i].TryGetValue(key, out var v, shouldCheckSystem: false)) Ccw.Log($"keys lookup {theme} in app.{i} {key} = {Say(v)}");
        }
        core.SetRequestedThemeForSubTree(was);
    }

    /* XAMLSHIM_INK=NAME: for every text block NAME, up to the root: the theme, and where the colour of the text comes from */
    static void Ink(Mux.DependencyObject at, string name)
    {
        if (at is Microsoft.UI.Xaml.Controls.TextBlock text && text.Name == name)
        {
            const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            int depth = 0;
            for (Mux.DependencyObject? p = text; p != null; p = Mux.Media.VisualTreeHelper.GetParent(p))
            {
                var f = p as Mux.FrameworkElement;
                var property = p switch { Microsoft.UI.Xaml.Controls.TextBlock => Microsoft.UI.Xaml.Controls.TextBlock.ForegroundProperty, Microsoft.UI.Xaml.Controls.Control => Microsoft.UI.Xaml.Controls.Control.ForegroundProperty,
                                          Microsoft.UI.Xaml.Controls.ContentPresenter => Microsoft.UI.Xaml.Controls.ContentPresenter.ForegroundProperty, _ => null };
                object? Field(string n) => typeof(Mux.FrameworkElement).GetField(n, own)?.GetValue(p);
                string Colour(object? b) => b is Mux.Media.SolidColorBrush s ? $"{s.Color}" : b?.GetType().Name ?? "none";
                Ccw.Log($"ink {depth++} {p.GetType().Name} {f?.Name}: theme {f?.ActualTheme} asked {f?.RequestedTheme}, foreground {(property == null ? "-" : Colour(p.GetValue(property)))} "
                      + $"local {(property == null ? "-" : Colour(p.ReadLocalValue(property) is var v && v != Mux.DependencyProperty.UnsetValue ? v : null))} style {(f?.Style == null ? "none" : "set")} "
                      + $"theme's {Colour(Field("_themeForeground"))} frozen {Field("_isForegroundFrozen")} parent {(f?.Parent as Mux.FrameworkElement)?.GetType().Name}");
            }
        }
        for (int i = 0, n = Mux.Media.VisualTreeHelper.GetChildrenCount(at); i < n; i++) Ink(Mux.Media.VisualTreeHelper.GetChild(at, i), name);
    }

    /* XAMLSHIM_FRAMES=1: frames are drawn without a pause, and every two seconds the log has how many, and the longest time between two */
    static void LogFrames()
    {
        long last = System.Diagnostics.Stopwatch.GetTimestamp(), start = last;
        int frames = 0;
        double longest = 0;
        Mux.Media.CompositionTarget.Rendering += (_, _) =>
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            longest = Math.Max(longest, System.Diagnostics.Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
            last = now;
            frames++;
            var time = System.Diagnostics.Stopwatch.GetElapsedTime(start, now).TotalMilliseconds;
            if (time < 2000) return;
            Ccw.Log($"frames {frames} in {time:0} ms, {time / frames:0.0} ms each, longest {longest:0}");
            (start, frames, longest) = (now, 0, 0);
        };
    }
}

public unsafe partial class UI_Xaml_Window_Factory
{
    UI_Xaml_Window? current;

    int IUI_Xaml_IWindowStatics_Abi.get_Current(IntPtr* result)
    {
        current ??= new UI_Xaml_Window { UnoWindow = XamlShim.UnoHostApp.MainWindow };
        *result = Ccw.GetDefault(current);
        return 0;
    }
}

// ---- elements ----

public unsafe partial class UI_Xaml_UIElement
{
    public Mux.UIElement UnoElement => (Mux.UIElement)UnoObject!;

    int IUI_Xaml_IUIElement_Abi.TransformToVisual(IntPtr visual, IntPtr* result)
    {
        var target = Shim.UnoOf(visual) as Mux.UIElement;
        var t = UnoElement.TransformToVisual(target);
        *result = Ccw.GetDefault(new UI_Xaml_Media_GeneralTransform { UnoObject = t });
        return 0;
    }
}

public unsafe partial class UI_Xaml_FrameworkElement
{
    Mux.FrameworkElement Fe => (Mux.FrameworkElement)UnoObject!;

    int IUI_Xaml_IFrameworkElement_Abi.get_ActualWidth(double* result)
    {
        *result = Fe.ActualWidth;
        if (Ccw.Calls) Ccw.Log($"get_ActualWidth {Fe.GetType().Name} {Fe.Name} = {*result}");
        return 0;
    }
    int IUI_Xaml_IFrameworkElement_Abi.get_ActualHeight(double* result)
    {
        *result = Fe.ActualHeight;
        if (Ccw.Calls) Ccw.Log($"get_ActualHeight {Fe.GetType().Name} {Fe.Name} = {*result}");
        return 0;
    }

    int IUI_Xaml_IFrameworkElement_Abi.SetBinding(IntPtr dp, IntPtr binding)
    {
        if (Shim.UnoOf(binding) is not Mux.Data.BindingBase b) return unchecked((int)0x80070057);   /* E_INVALIDARG */
        Fe.SetBinding(DependencyProperties.Of(dp, Fe).Uno, b);
        return 0;
    }
}

/* a state trigger of the application (derived from StateTriggerBase) sets its state through the protected SetActive */
public unsafe partial class UI_Xaml_StateTriggerBase
{
    static readonly System.Reflection.MethodInfo setActive = typeof(Mux.StateTriggerBase).GetMethod("SetActive",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, [typeof(bool)])!;

    int IUI_Xaml_IStateTriggerBaseProtected_Abi.SetActive(byte isActive)
    {
        setActive.Invoke(UnoObject, [isActive != 0]);
        return 0;
    }
}

public unsafe partial class UI_Xaml_Media_GeneralTransform
{
    int IUI_Xaml_Media_IGeneralTransform_Abi.TransformPoint(Foundation_Point point, Foundation_Point* result)
    {
        var p = ((Mux.Media.GeneralTransform)UnoObject!).TransformPoint(new Windows.Foundation.Point(point.X, point.Y));
        result->X = (float)p.X;
        result->Y = (float)p.Y;
        return 0;
    }
}

public unsafe partial class UI_Xaml_Controls_ContentControl
{
    /* any content: elements, values (the Calculator's digit buttons get a Char16) and the application's objects */
    int IUI_Xaml_Controls_IContentControl_Abi.put_Content(IntPtr value)
    {
        ((UnoControls.ContentControl)UnoObject!).Content = Boxing.UnboxObject(value);
        return 0;
    }
}

public unsafe partial class UI_Xaml_Controls_UserControl
{
    int IUI_Xaml_Controls_IUserControl_Abi.put_Content(IntPtr value)
    {
        ((UnoControls.UserControl)UnoObject!).Content = Shim.UnoOf(value) as Mux.UIElement;
        return 0;
    }
}


// ---- Frame and Page ----

public unsafe partial class UI_Xaml_Controls_Page
{
    /* the base implementations an application's override calls (Page::OnNavigatedTo(e)): they do nothing on Windows.
     * The stand-in of the page (Navigation.cs) calls the application's overrides. */
    int IUI_Xaml_Controls_IPageOverrides_Abi.OnNavigatedFrom(IntPtr e) => 0;
    int IUI_Xaml_Controls_IPageOverrides_Abi.OnNavigatedTo(IntPtr e) => 0;
    int IUI_Xaml_Controls_IPageOverrides_Abi.OnNavigatingFrom(IntPtr e) => 0;

    /* the Frame showing this page: the nearest Uno Frame among its ancestors */
    int IUI_Xaml_Controls_IPage_Abi.get_Frame(IntPtr* result)
    {
        *result = IntPtr.Zero;
        /* the frame that made the page, known before the page is in its tree (OnNavigatedTo of the first page) */
        if (((UnoControls.Page)UnoObject!).Frame is { } own)
        {
            *result = Ccw.GetDefault(Shim.For(own));
            return 0;
        }
        for (var o = Mux.Media.VisualTreeHelper.GetParent((Mux.DependencyObject)UnoObject!); o != null; o = Mux.Media.VisualTreeHelper.GetParent(o))
        {
            if (o is UnoControls.Frame f)
            {
                *result = Ccw.GetDefault(Shim.For(f));
                return 0;
            }
        }
        return 0;
    }
}

public unsafe partial class UI_Xaml_Controls_Frame_Factory
{
    int IUI_Xaml_Controls_IFrameFactory_Abi.CreateInstance(IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Shim.Compose(new UI_Xaml_Controls_Frame { UnoObject = NativeControls.TakePending(typeof(UnoControls.Frame)) ?? new UnoControls.Frame() }, outer, inner, result);
}

public unsafe partial class UI_Xaml_Controls_Page_Factory
{
    int IUI_Xaml_Controls_IPageFactory_Abi.CreateInstance(IntPtr outer, IntPtr* inner, IntPtr* result)
    {
        /* a page that Uno's Frame makes: the application's page is composed over its stand-in */
        var page = new UI_Xaml_Controls_Page { UnoObject = NativeControls.TakePending(typeof(UnoControls.Page)) ?? new UnoControls.Page() };
        return Shim.Compose(page, outer, inner, result);
    }
}

// ---- DispatcherTimer ----

public unsafe partial class UI_Xaml_DispatcherTimer
{
    readonly Mux.DispatcherTimer timer = new();

    int IUI_Xaml_IDispatcherTimer_Abi.put_Interval(long ticks) { timer.Interval = TimeSpan.FromTicks(ticks); return 0; }
    int IUI_Xaml_IDispatcherTimer_Abi.Start() { timer.Start(); return 0; }
    int IUI_Xaml_IDispatcherTimer_Abi.Stop() { timer.Stop(); return 0; }

    int IUI_Xaml_IDispatcherTimer_Abi.get_Interval(long* result) { *result = timer.Interval.Ticks; return 0; }
    int IUI_Xaml_IDispatcherTimer_Abi.get_IsEnabled(byte* result) { *result = (byte)(timer.IsEnabled ? 1 : 0); return 0; }

    readonly Dictionary<long, (IntPtr Native, EventHandler<object> Handler)> ticks = new();

    int IUI_Xaml_IDispatcherTimer_Abi.add_Tick(IntPtr handler, long* token)
    {
        if (handler == IntPtr.Zero) return unchecked((int)0x80070057);   /* E_INVALIDARG */
        Ccw.ComAddRef(handler);
        long mine = Shim.Token();
        /* Uno raises Tick from a copy of the handler list, so a handler that another handler removed in the same
         * tick is still called: it takes its reference while it is still registered, or does nothing */
        EventHandler<object> tick = (s, e) =>
        {
            lock (ticks)
            {
                if (!ticks.ContainsKey(mine)) return;
                Ccw.ComAddRef(handler);
            }
            try { Shim.Raise(handler, this, null); }
            finally { Ccw.ComRelease(handler); }
        };
        lock (ticks) ticks[mine] = (handler, tick);
        timer.Tick += tick;
        *token = mine;
        return 0;
    }

    /* as on Windows: removing a handler that is not there is no error */
    int IUI_Xaml_IDispatcherTimer_Abi.remove_Tick(long token)
    {
        (IntPtr Native, EventHandler<object> Handler) found;
        lock (ticks) if (!ticks.Remove(token, out found)) return 0;
        timer.Tick -= found.Handler;
        Ccw.ComRelease(found.Native);
        return 0;
    }
}

public unsafe partial class UI_Xaml_DispatcherTimer_Factory
{
    int IUI_Xaml_IDispatcherTimerFactory_Abi.CreateInstance(IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Shim.Compose(new UI_Xaml_DispatcherTimer(), outer, inner, result);
}
