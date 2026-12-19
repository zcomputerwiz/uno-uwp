// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// A list scrolled far away from its focused item (BXAML-28). WinUI's panel never recycles the focused container: it
// keeps it off screen until it loses the focus (ModernCollectionBasePanel's focused container, "garbage section";
// microsoft-ui-xaml, MIT), so ChangeView to the end of a list stays there. Uno's virtualizing panel recycles it like
// any other; the unloaded item moves the focus to the next focusable element (Control.OnUnloaded), and that move
// brings its item into view, back at the top. Here the focus still moves as in Uno, but a move away from an item that
// is leaving the tree does not scroll: the new element's bring-into-view request is marked handled at its source,
// before it reaches the ScrollContentPresenter, which ignores handled requests.

using Mux = Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace XamlShim.Abi;

static class RecycledFocus
{
    static bool hooked;
    static readonly Windows.Foundation.TypedEventHandler<Mux.UIElement, Mux.BringIntoViewRequestedEventArgs> quiet = Quiet;
    static Mux.UIElement? quieted;

    public static void Hook()
    {
        if (hooked) return;
        hooked = true;
        FocusManager.LosingFocus += (_, e) =>
        {
            /* unloaded first, then Control.OnUnloaded moves the focus: IsLoaded is already false */
            if (e.OldFocusedElement is not SelectorItem old || old.IsLoaded) return;
            if (e.NewFocusedElement is not Mux.UIElement next) return;
            Release();
            next.AddHandler(Mux.UIElement.BringIntoViewRequestedEvent, quiet, true);
            quieted = next;
            Ccw.Trace($"focus from a recycled item: {next.GetType().Name} gets it without a scroll");
            /* the request comes at the end of the same focus move; nothing else of the element is touched later */
            next.DispatcherQueue?.TryEnqueue(Release);
        };
    }

    /* removed by the queued Release, not here: Uno is walking the element's handlers */
    static void Quiet(Mux.UIElement sender, Mux.BringIntoViewRequestedEventArgs args) => args.Handled = true;

    static void Release()
    {
        quieted?.RemoveHandler(Mux.UIElement.BringIntoViewRequestedEvent, quiet);
        quieted = null;
    }
}
