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
        Ccw.Log($"focus at start: Window.Activate, CoreWindow activated before {active}, in front {FrameworkView.CoreHwnd != IntPtr.Zero && GetForegroundWindow() == FrameworkView.CoreHwnd}");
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
        if (done || window.Content is not FrameworkElement content) { Ccw.Log($"focus at start: not started (done {done}, content {window.Content?.GetType().Name ?? "none"})"); return; }
        Ccw.Log($"focus at start: started, {turns} turns, content loaded {content.IsLoaded}");
        done = true;
        waiting = null;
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
                Ccw.Log($"focus at start: not given (root {content.XamlRoot != null}, focused already {(content.XamlRoot == null ? "-" : FocusManager.GetFocusedElement(content.XamlRoot)?.GetType().Name)})");
                return false;
            }
            if (managerOf == null || observer == null) { Ccw.Log("focus at start: Uno's focus observer not found"); return false; }
            var parameters = managerOf.GetParameters();
            var manager = managerOf.Invoke(null, parameters.Length == 2 ? [content, parameters[1].DefaultValue] : [content]);
            if (manager == null || observer.GetValue(manager) is not { } focusObserver) return false;
            var process = focusObserver.GetType().GetMethod("ProcessNavigateFocusRequest", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            process?.Invoke(focusObserver, [new XamlSourceFocusNavigationRequest(XamlSourceFocusNavigationReason.First)]);
            var now = FocusManager.GetFocusedElement(root);
            Ccw.Log($"focus at start: {now?.GetType().Name ?? "none"}");
            return now != null;
        }
        catch (Exception e)
        {
            Ccw.Log($"focus at start failed: {e.GetType().Name} {e.Message}");
            return false;
        }
    }
}
