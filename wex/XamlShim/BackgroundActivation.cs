// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Application.OnBackgroundActivated, the way Windows.UI.Xaml does it (measured on Windows 11 with WineExplorer's
// tests/uwp/appservice/xaml probe): CoreApplication.BackgroundActivated is raised on a thread of its own, and XAML
// calls the application's OnBackgroundActivated on the view's thread, the thread App was constructed on. A process
// started for an app service gets no SetWindow, Load, Run or launch: App is constructed on the view's thread before the
// first OnBackgroundActivated, OnLaunched is never called, Window.Current has no CoreWindow or Dispatcher; later opens
// served by the same process get OnBackgroundActivated on that thread again.
//
// Here: the view's Initialize keeps the view's CoreDispatcher (Wine's twinapi.appcore runs it on the view's thread
// while the process serves app services) and adds a BackgroundActivated handler. The handler moves the call to the
// view's thread with RunAsync and waits until OnBackgroundActivated has returned: the task's deferral rules (it ends
// when the handlers have returned without a deferral) see the application's handler as Windows' do. The first one in
// a process that was not launched starts the Uno host there (the view's Run never comes); Launch constructs App,
// skips OnLaunched and delivers it.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XamlShim.Abi;

/* a native-callable delegate without arguments (DispatchedHandler: IUnknown and Invoke(), slot 3) */
public sealed unsafe class NativeAction : ShimObject
{
    readonly Action invoke;
    readonly (Guid, IntPtr, Func<object, bool>)[] table;
    static readonly IntPtr vtbl = MakeVtbl();

    public NativeAction(Guid iid, Action invoke)
    {
        this.invoke = invoke;
        table = [(iid, vtbl, _ => true)];
    }

    public override string RuntimeClassName => "NativeAction";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static IntPtr MakeVtbl()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(NativeAction), sizeof(IntPtr) * 4);
        var inspectable = stackalloc IntPtr[6];
        Ccw.FillInspectable(inspectable);
        v[0] = inspectable[0];
        v[1] = inspectable[1];
        v[2] = inspectable[2];
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Invoke;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Invoke(IntPtr block)
    {
        try { ((NativeAction)Ccw.Target(block)).invoke(); return 0; }
        catch (Exception e) { return Ccw.Fail("NativeAction.Invoke", e); }
    }
}

public static unsafe class BackgroundActivation
{
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, Guid* iid, IntPtr* factory);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    static readonly Guid IID_IBackgroundActivatedEventArgs = new("ab14bee0-e760-440e-a91c-44796de3a92d");
    static readonly Guid IID_DispatchedHandler = new("d1f276c4-98d8-4636-bf49-eb79507548e9");

    /* the view's CoreDispatcher (AddRef'd) and thread; the view's Run (the Uno host) */
    public static IntPtr ViewDispatcher;
    static uint viewThread;
    static Action? runHost;
    static bool hostStarted;

    /* a process started for an app service: no launch (Launch skips OnLaunched) */
    public static bool StartedForBackground { get; private set; }

    /* activations that came before App existed: delivered by AppReady, on the view's thread */
    static readonly Queue<(IntPtr Args, ManualResetEventSlim Done)> pending = new();

    /* twinapi.appcore's accept (WineExplorer): the caller's open is answered once the activation reaches the
     * application, which for XAML is once App exists; null on a Wine without it (it then accepts before raising) */
    static delegate* unmanaged[Stdcall]<IntPtr, int> accept;

    static void DeferAccept()
    {
        if (!NativeLibrary.TryLoad("twinapi.appcore.dll", out var module)) return;
        if (!NativeLibrary.TryGetExport(module, "WexBackgroundActivationDeferAccept", out var defer) ||
            !NativeLibrary.TryGetExport(module, "WexBackgroundActivationAccept", out var take))
        {
            Ccw.Log("twinapi.appcore accepts activations itself (no WexBackgroundActivationDeferAccept)");
            return;
        }
        ((delegate* unmanaged[Stdcall]<void>)defer)();
        accept = (delegate* unmanaged[Stdcall]<IntPtr, int>)take;
        Ccw.Log("activations are accepted once App exists");
    }

    /* on the view's thread, in the view's Initialize */
    public static void Hook(IntPtr view, Action run)
    {
        runHost = run;
        viewThread = GetCurrentThreadId();
        DeferAccept();
        IntPtr window, dispatcher;
        if (ApplicationModel_Core_ICoreApplicationView_Call.get_CoreWindow(view, &window) >= 0 && window != IntPtr.Zero)
        {
            if (UI_Core_ICoreWindow_Call.get_Dispatcher(window, &dispatcher) >= 0) ViewDispatcher = dispatcher;
            Ccw.ComRelease(window);
        }

        var name = HString.Create("Windows.ApplicationModel.Core.CoreApplication");
        var iid = Iids.ApplicationModel_Core_ICoreApplication2;
        IntPtr core;
        int hr = RoGetActivationFactory(name, &iid, &core);
        HString.Delete(name);
        if (hr < 0) { Ccw.Log($"BackgroundActivated: no ICoreApplication2 ({hr:x8})"); return; }
        /* EventHandler<BackgroundActivatedEventArgs> */
        var handlerIid = PInterface.Iid("pinterface({9de1c535-6ae1-11e0-84e1-18a905bcc53f};rc(Windows.ApplicationModel.Activation.BackgroundActivatedEventArgs;" +
                                        PInterface.Sig(IID_IBackgroundActivatedEventArgs) + "))");
        var h = Ccw.Get(new NativeDelegate(handlerIid, (_, args) => Raised(args)), handlerIid);
        long token;
        hr = ApplicationModel_Core_ICoreApplication2_Call.add_BackgroundActivated(core, h, &token);
        Ccw.ComRelease(h);
        Ccw.ComRelease(core);
        Ccw.Log($"CoreApplication.BackgroundActivated {handlerIid} {hr:x8}, view dispatcher {(ViewDispatcher != IntPtr.Zero ? "kept" : "none")}");
    }

    /* CoreApplication.BackgroundActivated, on the thread that raises it: the application's OnBackgroundActivated on
     * the view's thread, and wait until it has returned */
    static void Raised(IntPtr args)
    {
        if (args == IntPtr.Zero) return;
        Ccw.ComAddRef(args);
        /* not disposed when delivered here: an activation queued for AppReady sets it later */
        var done = new ManualResetEventSlim();
        if (GetCurrentThreadId() == viewThread || ViewDispatcher == IntPtr.Zero)
        {
            Ccw.Log($"BackgroundActivated on {(ViewDispatcher == IntPtr.Zero ? "a process without a view dispatcher" : "the view's thread")}: delivered here");
            Deliver(args, done);
            return;
        }
        var action = Ccw.Get(new NativeAction(IID_DispatchedHandler, () => Deliver(args, done)), IID_DispatchedHandler);
        IntPtr operation;
        int hr = UI_Core_ICoreDispatcher_Call.RunAsync(ViewDispatcher, 0 /* Normal */, action, &operation);
        Ccw.ComRelease(action);
        if (hr < 0)
        {
            Ccw.Log($"BackgroundActivated: RunAsync failed {hr:x8}");
            Ccw.ComRelease(args);
            return;
        }
        Ccw.ComRelease(operation);
        done.Wait();
        done.Dispose();
    }

    /* on the view's thread */
    static void Deliver(IntPtr args, ManualResetEventSlim done)
    {
        if (UI_Xaml_Application.Current == null)
        {
            if (launchEnded)
            {
                /* the launch is over and made no App: nothing will ever take it */
                Fail(args, done, "the application has no App");
                return;
            }
            lock (pending) pending.Enqueue((args, done));
            if (hostStarted || runHost == null) return;   /* LaunchEnded settles it */
            /* the process was started for an app service: the view's Run never comes, so the Uno host starts here (it
             * runs on this thread until the process ends; Launch constructs App, LaunchEnded delivers what is pending).
             *
             * Deliberate nesting: this runs inside the view dispatcher's RunAsync callback, so the Uno host's loop (and
             * the CoreDispatcher loop EnterCoreDispatcherLoop starts in it) pumps the view's dispatcher re-entrantly,
             * which is what makes later activations, Suspending and Resuming arrive on this thread. It relies on Wine's
             * CoreDispatcher (twinapi.appcore) allowing ProcessEvents inside one of its own callbacks; a dispatcher that
             * refused nesting would break app services of XAML applications. */
            hostStarted = true;
            StartedForBackground = true;
            Ccw.Log("BackgroundActivated before a launch: the Uno host starts on the view's thread without a launch");
            try { runHost(); }
            finally { LaunchEnded(); }   /* a host that failed before Launch: settle what waits */
            return;
        }
        Call(args, done);
    }

    static bool launchEnded;

    /* Launch is over (every way out of it, App made or not), on the view's thread: deliver what is pending if App
     * exists, fail it otherwise; later activations go straight to App or fail at once */
    public static void LaunchEnded()
    {
        launchEnded = true;
        if (UI_Xaml_Application.Current != null) { AppReady(); return; }
        if (StartedForBackground)
        {
            /* a process started for an app service whose App could not be created serves nothing: it ends, as on
             * Windows (measured: the open fails with AppUnavailable and the process is gone). It ends before the
             * waiting activations are released, so none is accepted: the broker answers their opens AppUnavailable
             * when the process is gone. */
            Ccw.Log("started for an app service without an App: the process ends");
            ExitProcess(1);
        }
        while (true)
        {
            (IntPtr Args, ManualResetEventSlim Done) next;
            lock (pending) { if (pending.Count == 0) break; next = pending.Dequeue(); }
            Fail(next.Args, next.Done, "no App was created");
        }
    }

    [DllImport("kernel32.dll")] static extern void ExitProcess(uint code);

    static void Fail(IntPtr args, ManualResetEventSlim done, string why)
    {
        Ccw.Log($"OnBackgroundActivated not called: {why}; the activation ends without a handler");
        Ccw.ComRelease(args);
        done.Set();
    }

    static void Call(IntPtr args, ManualResetEventSlim done)
    {
        try
        {
            var app = UI_Xaml_Application.Current!;
            /* the activation reaches the application now: the caller's open is answered (as on Windows, before the
             * handler runs) */
            if (accept != null) accept(args);
            var overrides = Ccw.Get(app, Iids.UI_Xaml_IApplicationOverrides2);
            int hr = UI_Xaml_IApplicationOverrides2_Call.OnBackgroundActivated(overrides, args);
            Ccw.ComRelease(overrides);
            Ccw.Log($"OnBackgroundActivated {hr:x8}");
        }
        catch (Exception e) { Ccw.Log($"OnBackgroundActivated failed: {e}"); }
        finally
        {
            Ccw.ComRelease(args);
            done.Set();
        }
    }

    /* the view's Run has started the Uno host (a launch) */
    public static void HostRunning() => hostStarted = true;

    /* on the view's thread, once App exists (after OnLaunched, or instead of it in a process started for an app service) */
    public static void AppReady()
    {
        while (true)
        {
            (IntPtr Args, ManualResetEventSlim Done) next;
            lock (pending) { if (pending.Count == 0) return; next = pending.Dequeue(); }
            Call(next.Args, next.Done);
        }
    }
}
