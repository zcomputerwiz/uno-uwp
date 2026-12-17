// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The selection of a list while the application changes the items it shows. Uno moves SelectedIndex step by step and takes
// each step for a choice: SelectionChanged comes for an item that only has another index, and of several selected items
// some drop out or all do. On Windows (recordings of Windows 10, lists session of tests/uwp/xaml/cx-probe) the selected
// items stay, but for those that leave the list, and there is an event only if one did.
//
// A change is put between Begin and End: Uno raises no event and leaves SelectedItems alone meanwhile, the indices of the
// selected items follow the change here, and End gives the list the result.
using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;

namespace XamlShim.Abi;

static class ListSelections
{
    sealed class State
    {
        public readonly List<(object? Item, int Index)> Chosen = [];       /* in the order of SelectedItems */
        public bool Watched, Applying;
        /* while a change is open */
        public int Depth;
        public bool Several, Reset, WasSilent, WasInternal;
        public object? Item, Source;
    }

    public readonly struct Open(List<Selector> lists) { public readonly List<Selector> Lists = lists; }

    static readonly ConditionalWeakTable<Selector, State> states = new();
    /* Uno's own mark that it is changing SelectedItems itself: nothing follows from a change of it or of SelectedIndex then */
    static readonly FieldInfo? internally = Known(typeof(ListViewBase).GetField("_modifyingSelectionInternally", BindingFlags.Instance | BindingFlags.NonPublic));

    static FieldInfo? Known(FieldInfo? field)
    {
        if (field?.FieldType == typeof(bool)) return field;
        Ccw.Log("ListViewBase: not Uno's known class, several selected items can get lost when the list changes");
        return null;
    }

    static State Of(Selector list) => states.GetValue(list, _ => new State());

    /* the list gets a source whose changes are reported here */
    public static void Watch(Selector list)
    {
        var state = Of(list);
        if (state.Watched || list is not ListViewBase { SelectedItems: INotifyCollectionChanged items } rows) return;
        state.Watched = true;
        items.CollectionChanged += (_, e) => Chosen(rows, state, e);
        Sync(rows, state);
    }

    static void Chosen(ListViewBase list, State state, NotifyCollectionChangedEventArgs e)
    {
        if (state.Applying) return;
        if (!CollectionViews.SeveralItems(list)) { state.Chosen.Clear(); return; }
        var (chosen, count) = (state.Chosen, list.SelectedItems.Count);
        if (count == 0) chosen.Clear();
        else if (e.Action == NotifyCollectionChangedAction.Add && chosen.Count == count - 1 && e.NewStartingIndex == count - 1)
            chosen.Add((list.SelectedItems[count - 1], Find(list, list.SelectedItems[count - 1], chosen)));
        else if (e.Action == NotifyCollectionChangedAction.Remove && chosen.Count == count + 1 && e.OldItems?.Count == 1)
            chosen.RemoveAt(e.OldStartingIndex);
        else Sync(list, state);
    }

    /* looks up what is not known; a handler of the application can have changed the selection or the list before we were told */
    static void Sync(ListViewBase list, State state)
    {
        var known = state.Chosen.ToList();
        state.Chosen.Clear();
        if (!CollectionViews.SeveralItems(list)) return;
        foreach (var item in list.SelectedItems)
        {
            int at = known.FindIndex(k => ReferenceEquals(k.Item, item));
            state.Chosen.Add(at >= 0 ? known[at] : (item, Find(list, item, state.Chosen)));
            if (at >= 0) known.RemoveAt(at);
        }
    }

    static bool InStep(ListViewBase list, State state)
    {
        if (state.Chosen.Count != list.SelectedItems.Count) return false;
        for (int i = 0; i < state.Chosen.Count; i++)
            if (!ReferenceEquals(state.Chosen[i].Item, list.SelectedItems[i])) return false;
        return true;
    }

    /* Many items at once are mostly selected in the list's order: the one after the last first, so that this is no search
     * of the whole list for each. */
    static int Find(Selector list, object? item, List<(object? Item, int Index)> before)
    {
        int next = before.Count > 0 ? before[^1].Index + 1 : 0;
        if (next > 0 && next < list.Items.Count && Equals(ItemAt(list, next), item)) return next;
        if (list.ItemsSource is NativeList own) return own.IndexOf(item);
        if (list.ItemsSource is not ICollectionView { CollectionGroups: { } groups }) return list.Items.IndexOf(item);
        int start = 0;
        foreach (ICollectionViewGroup group in groups)
        {
            int at = NativeList.Behind(group.GroupItems) is { } items ? items.IndexOf(item) : group.GroupItems.IndexOf(item!);
            if (at >= 0) return start + at;
            start += group.GroupItems.Count;
        }
        return -1;
    }

    static object? ItemAt(Selector list, int index) => list.ItemsSource switch
    {
        NativeList own => own[index],
        ICollectionView { CollectionGroups: { } groups } => CollectionViews.ItemAt(groups, index),
        _ => list.Items[index],
    };

    /* a change of the items of these lists starts */
    public static Open Begin(IEnumerable<Selector> lists)
    {
        var open = new List<Selector>();
        try
        {
            foreach (var list in lists)
            {
                if (open.Contains(list)) continue;
                bool several = CollectionViews.SeveralItems(list);
                if (several && internally == null) continue;
                var state = Of(list);
                if (state.Depth > 0) { state.Depth++; open.Add(list); continue; }
                (state.Several, state.Reset, state.Item, state.Source) = (several, false, list.SelectedItem, list.ItemsSource);
                state.WasSilent = CollectionViews.IsSilent(list);
                state.WasInternal = several && (bool)internally!.GetValue(list)!;
                state.Depth = 1;            /* from here on End restores what it finds in the state */
                open.Add(list);
                CollectionViews.Silenced(list, true);
                if (several) internally!.SetValue(list, true);
            }
        }
        catch (Exception)           /* the lists opened so far are not left silent */
        {
            try { End(new(open)); } catch (Exception) { }
            throw;
        }
        return new(open);
    }

    /* at start, gone items left and added ones came */
    public static void Edit(IEnumerable<Selector> lists, int start, int gone, int added)
    {
        foreach (var list in lists)
        {
            if (!states.TryGetValue(list, out var state) || state.Depth == 0 || !state.Several) continue;
            for (int i = 0; i < state.Chosen.Count; i++)
                if (state.Chosen[i] is var (item, at) && at >= start)
                    state.Chosen[i] = (item, at < start + gone ? -1 : at - gone + added);
        }
    }

    /* items were replaced as a whole: an item stays selected if an equal one is at its index (Selector::NotifyOfSourceChanged of WinUI, MIT) */
    public static void Reset(IEnumerable<Selector> lists)
    {
        foreach (var list in lists)
            if (states.TryGetValue(list, out var state)) state.Reset = true;
    }

    /* Uno ends the silence itself when it refuses an item that is not in the list */
    public static void Quiet(Open open)
    {
        foreach (var list in open.Lists) CollectionViews.Silenced(list, true);
    }

    /* The change is complete. First every list gets its result, then the events come: a handler of the application can use
     * any of the lists. Each list has its turn, also when a handler fails in the turn of another. */
    public static void End(Open open)
    {
        ExceptionDispatchInfo? failure = null;
        var events = new List<(Selector List, object[] Removed, object[] Added)>();
        foreach (var list in open.Lists)
            try { if (Finish(list, Of(list)) is var (removed, added)) events.Add((list, removed, added)); }
            catch (Exception e) { failure ??= ExceptionDispatchInfo.Capture(e); }
        foreach (var (list, removed, added) in events)
            try { CollectionViews.RaiseSelectionChanged(list, removed, added); }
            catch (Exception e) { failure ??= ExceptionDispatchInfo.Capture(e); }
        failure?.Throw();
    }

    /* the event to raise, if any */
    static (object[] Removed, object[] Added)? Finish(Selector list, State state)
    {
        if (--state.Depth > 0) return null;
        var (item, gone) = (state.Item, new List<object>());
        (state.Item, bool same) = (null, ReferenceEquals(state.Source, list.ItemsSource));
        state.Source = null;
        CollectionViews.Silenced(list, true);
        try { if (state.Several) Apply((ListViewBase)list, state, same, gone); }
        finally
        {
            if (state.Several) internally!.SetValue(list, state.WasInternal);
            CollectionViews.Silenced(list, state.WasSilent);
        }
        if (state.WasSilent) return null;
        if (state.Several) return gone.Count > 0 ? ([.. gone], []) : null;
        if (Equals(item, list.SelectedItem)) return null;
        return (item == null ? [] : [item], list.SelectedItem is { } now ? [now] : []);
    }

    static void Apply(ListViewBase list, State state, bool same, List<object> gone)
    {
        if (!InStep(list, state)) Sync(list, state);
        var (chosen, count) = (state.Chosen, list.Items.Count);
        state.Applying = true;
        try
        {
            for (int i = 0; i < chosen.Count; i++)
            {
                var (item, at) = chosen[i];
                if (same && at >= 0 && at < count && (!state.Reset || Equals(item, ItemAt(list, at)))) continue;
                chosen.RemoveAt(i);
                list.SelectedItems.RemoveAt(i--);
                if (item != null) gone.Add(item);
            }
            int first = chosen.Count > 0 ? chosen[0].Index : -1;
            if (list.SelectedIndex != first) list.SelectedIndex = first;
            if (!ReferenceEquals(list.SelectedItem, first < 0 ? null : chosen[0].Item)) list.SelectedItem = first < 0 ? null : chosen[0].Item;
            Mark(list, chosen);
        }
        finally { state.Applying = false; }
    }

    /* When SelectedIndex moves, Uno takes the mark from the row at the old index, which can be another selected item's by
     * now. Rows made later get theirs from SelectedItems. */
    static void Mark(ListViewBase list, List<(object? Item, int Index)> chosen)
    {
        if (list.ItemsPanelRoot is { } panel && panel.Children.Count < chosen.Count)        /* most of them have no row */
        {
            var indices = chosen.Select(c => c.Index).ToHashSet();
            foreach (var child in panel.Children)
                if (child is SelectorItem { IsSelected: false } row && indices.Contains(list.IndexFromContainer(row))) row.IsSelected = true;
            return;
        }
        foreach (var (_, at) in chosen)
            if (list.ContainerFromIndex(at) is SelectorItem { IsSelected: false } row) row.IsSelected = true;
    }
}
