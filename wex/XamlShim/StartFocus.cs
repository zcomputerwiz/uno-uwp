// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The keyboard focus when a window opens (BXAML-24). On Windows 10 the first element of an application's window that can
// take the focus has it, by keyboard, before any input: the window's activation moves the focus into its content as a
// Tab would (WinUI's FocusObserver, reason First; microsoft-ui-xaml, MIT). Uno does that only for a Page that loads, so
// content that is not a Page started with no focus, and the first key went nowhere. Here the window's content asks
// Uno's FocusObserver for that move when the window is first activated and its content has loaded, when nothing has the
// focus by then. The activation is the CoreWindow's (WM_ACTIVATE, CoreWindowHost) or, for a window of its own, Uno's.
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace XamlShim.Abi;

static class StartFocus
{
    static readonly MethodInfo? managerOf = typeof(UIElement).Assembly.GetType("Uno.UI.Xaml.Core.VisualTree")?
        .GetMethod("GetFocusManagerForElement", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
    static readonly PropertyInfo? observer = typeof(FocusManager).GetProperty("FocusObserver", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly MethodInfo? process = observer?.PropertyType.GetMethod("ProcessNavigateFocusRequest",
        BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, [typeof(XamlSourceFocusNavigationRequest)]);
    const BindingFlags Inner = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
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
        observer == null ? "FocusManager.FocusObserver" : null,
        process == null || process.ReturnType != typeof(bool)
            ? "FocusObserver.ProcessNavigateFocusRequest(XamlSourceFocusNavigationRequest) as bool" : null,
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

    static void KeyboardFirst(Window window, UIElement content)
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

    static bool active, done;
    static Window? waiting;

    /* the CoreWindow was activated or deactivated */
    public static void CoreActivated(bool on)
    {
        if (!on) return;
        active = true;
        if (waiting is { } window) Start(window, 1);
    }

    /* Window.Activate: at the window's first activation, which may have come before */
    public static void After(Window window)
    {
        if (done) return;
        Ccw.Trace($"focus at start: Window.Activate, CoreWindow activated before {active}, in front {FrameworkView.CoreHwnd != IntPtr.Zero && GetForegroundWindow() == FrameworkView.CoreHwnd}");
        if (active || (FrameworkView.CoreHwnd != IntPtr.Zero && GetForegroundWindow() == FrameworkView.CoreHwnd)) { Start(window, 2); return; }
        waiting = window;
        void Activated(object sender, WindowActivatedEventArgs e)
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) return;
            window.Activated -= Activated;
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
        KeyboardFirst(window, content);
        FocusRect.Hook();
        if (content.IsLoaded) { Queue(content, turns); return; }
        void Loaded(object sender, RoutedEventArgs e) { content.Loaded -= Loaded; Queue(content, turns); }
        content.Loaded += Loaded;
    }

    static void Queue(FrameworkElement content, int turns) =>
        content.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (turns > 1) Queue(content, turns - 1); else Give(content);
        });

    public static bool Give(UIElement content)
    {
        try
        {
            if (content.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is { } had)
            {
                Ccw.Trace($"focus at start: not given (root {content.XamlRoot != null}, focused already {(content.XamlRoot == null ? "-" : FocusManager.GetFocusedElement(content.XamlRoot)?.GetType().Name)}, last input device {LastDevice(content)})");
                return false;
            }
            if (Missing.Length != 0)
            {
                if (!told) Ccw.Log($"focus at start: Uno's members not found: {Missing}");
                told = true;
                return false;
            }
            var parameters = managerOf!.GetParameters();
            var manager = managerOf.Invoke(null, parameters.Length == 2 ? [content, parameters[1].DefaultValue] : [content]);
            if (manager == null || observer!.GetValue(manager) is not { } focusObserver) return false;
            process!.Invoke(focusObserver, [new XamlSourceFocusNavigationRequest(XamlSourceFocusNavigationReason.First)]);
            var now = FocusManager.GetFocusedElement(root);
            Ccw.Trace($"focus at start: {now?.GetType().Name ?? "none"}");
            return now != null;
        }
        catch (Exception e)
        {
            Ccw.Log($"focus at start failed: {e.GetType().Name} {e.Message}");
            return false;
        }
    }
}
