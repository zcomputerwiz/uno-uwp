// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The keyboard focus when a window opens (BXAML-24, BXAML-50). On Windows 10, when nothing has the focus at the window's
// activation, the first element of the window that can take the focus gets it, or the last one when Shift is down at
// the activation, as a focus by code: by keyboard after a key, by pointer after a click (Win10-B g2, g3, probe 1.0.86.0;
// WinUI's CFocusManager::SetWindowFocus, microsoft-ui-xaml, MIT). Uno has that method (FocusManager.SetWindowFocus) but
// never calls it, so content that is not a Page started with no focus. Here the window's content calls it when the
// window is first activated and its content has loaded, when nothing has the focus by then, with Shift's state at the
// activation. The activation is the CoreWindow's (WM_ACTIVATE, CoreWindowHost) or, for a window of its own, Uno's.
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace XamlShim.Abi;

static class StartFocus
{
    static readonly MethodInfo? managerOf = typeof(UIElement).Assembly.GetType("Uno.UI.Xaml.Core.VisualTree")?
        .GetMethod("GetFocusManagerForElement", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
    const BindingFlags Inner = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    /* FocusManager.SetWindowFocus(bool isFocused, bool isShiftDown): WinUI's start focus, ported by Uno */
    static readonly MethodInfo? setWindowFocus = typeof(FocusManager).GetMethod("SetWindowFocus", Inner, [typeof(bool), typeof(bool)]);
    static readonly PropertyInfo? contentRoot = typeof(FocusManager).GetProperty("ContentRoot", Inner);
    static readonly PropertyInfo? inputManager = contentRoot?.PropertyType.GetProperty("InputManager", Inner);
    static readonly PropertyInfo? lastDevice = inputManager?.PropertyType.GetProperty("LastInputDeviceType", Inner);
    static readonly PropertyInfo? rootElement = typeof(Window).GetProperty("RootElement", Inner);
    /* Tab past the last tab stop leaves the content and comes back (Uno patch, BXAML-33/40): a CoreWindow application's
       window only, never a DesktopWindowXamlSource's (review M1) */
    static readonly PropertyInfo? tabLeaves = typeof(FocusManager).GetProperty("TabLeavesContent", Inner);

    /* Uno's internal members used here, as expected; Missing names those not found so (a self-test checks it) */
    internal static readonly string Missing = string.Join(", ", new[]
    {
        managerOf == null || managerOf.ReturnType != typeof(FocusManager) || managerOf.GetParameters() is not { Length: 1 or 2 } p ||
            !p[0].ParameterType.IsAssignableFrom(typeof(UIElement)) || (p.Length == 2 && !p[1].HasDefaultValue)
            ? "VisualTree.GetFocusManagerForElement(DependencyObject[, optional]) as FocusManager" : null,
        setWindowFocus == null || setWindowFocus.ReturnType != typeof(void) ? "FocusManager.SetWindowFocus(bool, bool)" : null,
        lastDevice == null || !lastDevice.PropertyType.IsEnum || !lastDevice.CanWrite ||
            !Enum.IsDefined(lastDevice.PropertyType, "None") || !Enum.IsDefined(lastDevice.PropertyType, "Keyboard")
            ? "FocusManager.ContentRoot.InputManager.LastInputDeviceType, writable, with None and Keyboard" : null,
        rootElement == null || rootElement.PropertyType != typeof(UIElement) ? "Window.RootElement as UIElement" : null,
        tabLeaves == null || tabLeaves.PropertyType != typeof(bool) || !tabLeaves.CanWrite ? "FocusManager.TabLeavesContent, a writable bool" : null,
    }.Where(m => m != null));

    /* the last input device Uno has, for the trace (BXAML-49: XamlShim no longer sets it at start) */
    static string LastDevice(UIElement element)
    {
        try
        {
            if (Missing.Length != 0) return "?";
            var parameters = managerOf!.GetParameters();
            var manager = managerOf.Invoke(null, parameters.Length == 2 ? [element, parameters[1].DefaultValue] : [element]);
            return manager != null && contentRoot!.GetValue(manager) is { } root && inputManager!.GetValue(root) is { } input
                ? lastDevice!.GetValue(input)?.ToString() ?? "?" : "?";
        }
        catch { return "?"; }
    }

    static void Prepare(Window window, UIElement content)
    {
        if (Missing.Length != 0) return;
        try
        {
            /* the window's root: in the tree already when the content has not loaded */
            var element = rootElement!.GetValue(window) as UIElement ?? content;
            var parameters = managerOf!.GetParameters();
            var manager = managerOf.Invoke(null, parameters.Length == 2 ? [element, parameters[1].DefaultValue] : [element]);
            if (manager == null || contentRoot!.GetValue(manager) is not { } root || inputManager!.GetValue(root) is not { } input)
            {
                Ccw.Log($"focus at start: no input manager for the window's root ({element.GetType().Name}, focus manager {manager != null})");
                return;
            }
            tabLeaves!.SetValue(manager, true);
            /* BXAML-49: the last input device is left as it is (None until the first input). On Windows 10 it is the
               real last input, from before the launch: the Calculator's focus by code at start (Results,
               FocusState.Programmatic) draws the focus rectangle after a key and not after a click (Win10-B calc2,
               Calculator 11.2607). XamlShim does not know the input that launched the application, so it starts as
               after a click; BXAML-24's keyboard start came from recordings that pressed Shift before each launch. */
            Ccw.Trace($"focus at start: last input device {lastDevice!.GetValue(input)}");
        }
        catch (Exception e) { Ccw.Log($"focus at start: last input device not set: {e.GetType().Name} {e.Message}"); }
    }
    static bool told;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetKeyState(int key);

    static bool active, done, shiftKnown, shiftDown;
    static Window? waiting;

    /* Shift's state at the window's first activation (WinUI takes it from the activation; GetKeyState is the state as of
       the message being handled) */
    static void NoteShift()
    {
        if (shiftKnown) return;
        shiftKnown = true;
        shiftDown = (GetKeyState(0x10) & 0x8000) != 0;
    }

    /* BXAML-52: WinUI raises Window.Activated first and gives the start focus after it (Win10-B g4, g5: "window activated,
       focus nothing", then GettingFocus, LostFocus, GotFocus), so an application that focuses an element in its Activated
       handler keeps it, with no start focus before. A CoreWindow application's Window.Activated is the CoreWindow's event
       (Wux.cs Relay), which Wine raises after WM_ACTIVATE; the start focus waits for that raise and is queued from it, so it
       runs after every handler of the raise, whatever their order. Without a raise within a second (a CoreWindow that
       raised it before XamlShim watched, or never does) it is given anyway, as before. */
    static readonly Guid coreActivatedHandler = new("26a73b35-a7f9-52db-88d6-15726deb2523");   /* TypedEventHandler<CoreWindow, WindowActivatedEventArgs> */
    static NativeDelegate? coreWatch;
    static bool watching, coreRaised;
    static FrameworkElement? pending;

    static unsafe void WatchCore()
    {
        if (coreWatch != null || FrameworkView.CoreWindow == IntPtr.Zero) return;
        coreWatch = new NativeDelegate(coreActivatedHandler, (sender, args) =>
        {
            /* IWindowActivatedEventArgs.get_WindowActivationState, the first method after IInspectable's */
            int state = 1;
            if (args != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)args)[6])(args, &state);
            /* every later activation change: WinUI calls SetWindowFocus at each (Win10-B g7: a deactivation raises
               LostFocus for the focused element and GotFocus nothing, a reactivation LostFocus nothing and GotFocus for
               it, each a new change; the focused element stays) */
            if (coreRaised)
            {
                QueueWindowFocus(state != 1);
                return;
            }
            if (state == 1 /* CoreWindowActivationState.Deactivated */)
            {
                /* the start focus given without a raise (the fallback below): this deactivation is the first later
                   change (review S2); a later first raise in state 0 still gives no second GotFocus */
                if (given != null)
                {
                    Ccw.Trace("window focus: first later change after the fallback: off");
                    coreRaised = true;
                    QueueWindowFocus(false);
                }
                return;
            }
            coreRaised = true;
            Ccw.Trace($"focus at start: CoreWindow.Activated raised, state {state}, waiting {pending != null}");
            if (pending is { } content) { pending = null; Queue(content, 1); }
        });
        var r = Ccw.Get(coreWatch, coreActivatedHandler);
        long token;
        int hr = UI_Core_ICoreWindow_Call.add_Activated(FrameworkView.CoreWindow, r, &token);
        Ccw.ComRelease(r);
        watching = hr >= 0;
        if (!watching) Ccw.Log($"focus at start: CoreWindow.Activated not watched: {hr:x8}");
    }

    /* the content has loaded: the start focus after the CoreWindow's Activated raise, or now when there is none to wait for */
    static void Proceed(FrameworkElement content, int turns)
    {
        if (!watching || coreRaised) { Queue(content, turns); return; }
        pending = content;
        var late = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        late.Tick += (s, e) =>
        {
            late.Stop();
            if (pending != content) return;
            pending = null;
            Ccw.Log("focus at start: no CoreWindow.Activated raise within a second; given without it");
            Queue(content, turns);
        };
        late.Start();
    }

    /* the CoreWindow was activated or deactivated */
    public static void CoreActivated(bool on)
    {
        Microsoft.UI.Xaml.Media.AcrylicBrush.OnWindowActivationChanged(on);
        if (!on) return;
        WatchCore();
        active = true;
        NoteShift();
        if (waiting is { } window) Start(window, 1);
    }

    /* Window.Activate: at the window's first activation, which may have come before */
    public static void After(Window window)
    {
        if (done) return;
        WatchCore();
        Ccw.Trace($"focus at start: Window.Activate, CoreWindow activated before {active}, in front {FrameworkView.CoreHwnd != IntPtr.Zero && GetForegroundWindow() == FrameworkView.CoreHwnd}");
        if (active || (FrameworkView.CoreHwnd != IntPtr.Zero && GetForegroundWindow() == FrameworkView.CoreHwnd)) { NoteShift(); Start(window, 2); return; }
        waiting = window;
        void Activated(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) return;
            window.Activated -= Activated;
            NoteShift();
            Start(window, 1);
        }
        window.Activated += Activated;
    }

    /* once the content has loaded, after what the application queued before (an activation that came before
       Window.Activate takes one more turn) and after a Page's own focus */
    static void Start(Window window, int turns)
    {
        if (done || window.Content is not FrameworkElement content) { Ccw.Trace($"focus at start: not started (done {done}, content {window.Content?.GetType().Name ?? "none"})"); return; }
        Ccw.Trace($"focus at start: started, {turns} turns, content loaded {content.IsLoaded}");
        done = true;
        waiting = null;
        started = window;
        Prepare(window, content);
        FocusRect.Hook();
        if (content.IsLoaded) { Proceed(content, turns); return; }
        void Loaded(object sender, RoutedEventArgs e) { content.Loaded -= Loaded; Proceed(content, turns); }
        content.Loaded += Loaded;
    }

    static void Queue(FrameworkElement content, int turns) =>
        content.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (turns > 1) Queue(content, turns - 1); else Give(content);
        });

    /* BXAML-54: the window the start focus was given in (set when it was given); each later activation change of the
       CoreWindow goes to the focus manager of its root, resolved each time, since the application may replace
       Window.Content (an extended splash page, then a Frame; review S1). A CoreWindow application's window only: a
       DesktopWindowXamlSource never takes this path (WatchCore is the CoreWindow's; review M1 of BXAML-33/40, N2) */
    static Window? started, given;

    /* queued from the raise, so it runs after the application's Activated handlers (Win10-B g7); Shift as at the
       activation (review N1) */
    static void QueueWindowFocus(bool on)
    {
        if (given is not { } window) return;
        bool shift = (GetKeyState(0x10) & 0x8000) != 0;
        window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () => WindowFocus(window, on, shift));
    }

    static void WindowFocus(Window window, bool on, bool shift)
    {
        if (Missing.Length != 0) return;
        try
        {
            if ((rootElement!.GetValue(window) as UIElement ?? window.Content) is not { } element) return;
            var parameters = managerOf!.GetParameters();
            var manager = managerOf.Invoke(null, parameters.Length == 2 ? [element, parameters[1].DefaultValue] : [element]);
            if (manager == null) { Ccw.Log($"window focus {(on ? "on" : "off")}: no focus manager for the window's root ({element.GetType().Name})"); return; }
            setWindowFocus!.Invoke(manager, [on, shift]);
            var now = element.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
            Ccw.Trace($"window focus {(on ? "on" : "off")}: {now?.GetType().Name ?? "none"} {(now as FrameworkElement)?.Name}");
        }
        catch (Exception e) { Ccw.Log($"window focus {(on ? "on" : "off")} failed: {e.GetType().Name} {e.Message}"); }
    }

    public static bool Give(UIElement content)
    {
        try
        {
            if (content.XamlRoot is not { } root)
            {
                Ccw.Trace($"focus at start: not given (no root, last input device {LastDevice(content)})");
                return false;
            }
            /* BXAML-52: with an element focused already (by the application's Activated handler, a Page, a dialog),
               SetWindowFocus is still called, as WinUI does at the activation: it raises the focus events again for that
               element, from nothing, as a new change (Win10-B g6: "lost focus nothing", "got focus 'box'", change 2) */
            var had = FocusManager.GetFocusedElement(root);
            if (had != null) Ccw.Trace($"focus at start: focused already {had.GetType().Name} {(had as FrameworkElement)?.Name}, its focus raised again");
            if (Missing.Length != 0)
            {
                if (!told) Ccw.Log($"focus at start: Uno's members not found: {Missing}");
                told = true;
                return false;
            }
            var parameters = managerOf!.GetParameters();
            var manager = managerOf.Invoke(null, parameters.Length == 2 ? [content, parameters[1].DefaultValue] : [content]);
            if (manager == null) return false;
            given = started;
            /* the first element (the last with Shift down) by code: by keyboard after a key, by pointer otherwise */
            setWindowFocus!.Invoke(manager, [true, shiftDown]);
            var now = FocusManager.GetFocusedElement(root);
            Ccw.Trace($"focus at start: {now?.GetType().Name ?? "none"} {(now as FrameworkElement)?.Name} {(now as Microsoft.UI.Xaml.Controls.Control)?.FocusState}, Shift down {shiftDown}, last input device {LastDevice(content)}");
            return now != null;
        }
        catch (Exception e)
        {
            Ccw.Log($"focus at start failed: {e.GetType().Name} {e.Message}");
            return false;
        }
    }
}
