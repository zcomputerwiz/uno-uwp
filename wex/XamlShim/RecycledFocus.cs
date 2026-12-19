// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// A list scrolled far away from its focused item (BXAML-28). WinUI's panel never recycles the focused container: it
// keeps it off screen until it loses the focus (ModernCollectionBasePanel's focused container, "garbage section";
// microsoft-ui-xaml, MIT), so ChangeView to the end of a list stays there. Uno's virtualizing panel recycles it like
// any other; the unloaded item moves the focus to the next focusable element (Control.OnUnloaded), and that move
// brings its item into view, back at the top. Here the focus still moves as in Uno, but a move away from an item that
// was recycled does not scroll: the new element's own bring-into-view request is marked handled at its source,
// before it reaches the ScrollContentPresenter, which ignores handled requests. Interim: the panel should keep the
// focused container as WinUI does, and this goes then.

using Mux = Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace XamlShim.Abi;

static class RecycledFocus
{
    static bool hooked;
    static readonly Windows.Foundation.TypedEventHandler<Mux.UIElement, Mux.BringIntoViewRequestedEventArgs> quiet = Quiet;
    static Mux.UIElement? quieted;
    /* the row that got the focus last, its list and its item: recycled or removed is told by the item */
    static WeakReference<SelectorItem>? row;
    static WeakReference<ItemsControl>? list;
    static object? item;

    public static void Hook()
    {
        if (hooked) return;
        hooked = true;
        FocusManager.GettingFocus += (_, e) =>
        {
            /* the container still holds its item here; CleanUpContainer clears it before a recycled one unloads */
            if (e.NewFocusedElement is SelectorItem s && ItemsControl.ItemsControlFromItemContainer(s) is { } owner)
            {
                row = new(s);
                list = new(owner);
                item = owner.ItemFromContainer(s);
            }
        };
        FocusManager.LosingFocus += (_, e) =>
        {
            /* unloaded first, then Control.OnUnloaded moves the focus: IsLoaded is already false */
            if (e.OldFocusedElement is not SelectorItem old || old.IsLoaded) return;
            if (e.NewFocusedElement is not Mux.UIElement next) return;
            /* recycled, not removed: its item is still in the list (an application that deletes the focused item gets
             * Uno's scroll to the neighbour, as on Windows) */
            if (row == null || !row.TryGetTarget(out var r) || r != old || list == null || !list.TryGetTarget(out var l) ||
                item == null || l.Items.IndexOf(item) < 0)
                return;
            Release();
            next.AddHandler(Mux.UIElement.BringIntoViewRequestedEvent, quiet, true);
            quieted = next;
            Ccw.Trace($"focus from a recycled item: {next.GetType().Name} gets it without a scroll");
            /* the request comes at the end of the same focus move; nothing else of the element is touched later */
            next.DispatcherQueue?.TryEnqueue(Release);
        };
    }

    /* only the focus move's own request: the new element's, the first one; removed by a queued Release, not here
     * (Uno is walking the element's handlers) */
    static void Quiet(Mux.UIElement sender, Mux.BringIntoViewRequestedEventArgs args)
    {
        if (sender != quieted || (args.TargetElement != sender && args.OriginalSource != sender)) return;
        args.Handled = true;
        quieted = null;
        sender.DispatcherQueue?.TryEnqueue(() => sender.RemoveHandler(Mux.UIElement.BringIntoViewRequestedEvent, quiet));
    }

    static void Release()
    {
        quieted?.RemoveHandler(Mux.UIElement.BringIntoViewRequestedEvent, quiet);
        quieted = null;
    }
}
