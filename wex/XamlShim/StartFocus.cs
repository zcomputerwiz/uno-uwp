// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The keyboard focus when a window opens (BXAML-24). On Windows 10 the first element of an application's window that can
// take the focus has it, by keyboard, before any input: the window's activation moves the focus into its content as a
// Tab would (WinUI's FocusObserver, reason First; microsoft-ui-xaml, MIT). Uno does that only for a Page that loads, so
// content that is not a Page started with no focus, and the first key went nowhere. Here the window's content asks
// Uno's FocusObserver for that move once it has loaded, when nothing has the focus by then.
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

    /* once the window's content has loaded */
    public static void After(Window window)
    {
        if (window.Content is not FrameworkElement content) return;
        if (content.IsLoaded) { Queue(content); return; }
        void Loaded(object sender, RoutedEventArgs e) { content.Loaded -= Loaded; Queue(content); }
        content.Loaded += Loaded;
    }

    /* after the loading has finished, so that a Page's own focus comes first */
    static void Queue(FrameworkElement content) =>
        content.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Give(content));

    public static bool Give(UIElement content)
    {
        try
        {
            if (content.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) != null) return false;
            if (managerOf == null || observer == null) return false;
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
