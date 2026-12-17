// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// CollectionViewSource.View and its groups (grouped lists): Uno's CollectionView and CollectionViewGroup, which are
// internal classes, as ICollectionView (with IVector<Object> over the items of all groups) and ICollectionViewGroup.
using System.Collections;
using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Windows.Foundation.Collections;

namespace XamlShim.Abi;

/* the name is the one Shim.TryFor looks for */
public sealed unsafe class UI_Xaml_Data_CollectionView : VectorShim, IUI_Xaml_Data_ICollectionView_Abi
{
    /* the view's items. Uno's own IndexOf of a grouped view looks among the groups, and its indexer throws the exception
     * of an empty sequence beyond the end. */
    sealed class Items : IAbiList
    {
        public UI_Xaml_Data_CollectionView? Owner;

        /* Uno hands a change of the view to the view's source, which for a grouped view is the application's list of
         * groups; Windows refuses it */
        ICollectionView Writable => View.CollectionGroups == null ? View : throw new NotImplementedException();
        ICollectionView View => (ICollectionView)Owner!.UnoObject!;

        public int Count => View.Count;
        public object? this[int index]
        {
            get
            {
                if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
                return View.CollectionGroups is { } groups ? CollectionViews.ItemAt(groups, index) : View[index];
            }
            set => Writable[index] = value!;
        }
        public int IndexOf(object? item)
        {
            int i = 0;
            foreach (var o in (IEnumerable)View)
            {
                if (Equals(o, item)) return i;
                i++;
            }
            return -1;
        }
        public void Insert(int index, object? item) => Writable.Insert(index, item!);
        public void RemoveAt(int index) => Writable.RemoveAt(index);
        public void Add(object? item) => Writable.Add(item!);
        public void Clear() => Writable.Clear();
    }

    readonly Items items;

    public UI_Xaml_Data_CollectionView() : this(new Items()) { }
    UI_Xaml_Data_CollectionView(Items items) : base(items, null, "Windows.UI.Xaml.Data.ICollectionView") { this.items = items; items.Owner = this; }

    /* ICollectionView first: the object's default interface */
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(UI_Xaml_Data_ICollectionView_Vtbl.Iid, UI_Xaml_Data_ICollectionView_Vtbl.Vtbl, _ => true), .. base.CustomInterfaces!];

    ICollectionView View => (ICollectionView)UnoObject!;

    int IUI_Xaml_Data_ICollectionView_Abi.get_CurrentItem(IntPtr* result)
    {
        int at = View.CurrentPosition;
        *result = at >= 0 && at < View.Count ? Boxing.BoxObject(items[at]) : IntPtr.Zero;
        return 0;
    }

    /* As on Windows the current position can be after the last item, and true is returned only for an item. Uno knows
     * no position after the last (its lists would fail on it): for them there is no current item then. */
    int Move(int target, byte* result)
    {
        CollectionViews.Chosen(View);
        int count = View.Count;
        target = Math.Clamp(target, -1, count);
        bool moved = target == View.CurrentPosition || View.MoveCurrentToPosition(target < count ? target : -1);
        if (moved && target == count) CollectionViews.SetPosition(View, count);
        *result = (byte)(moved && target >= 0 && target < count ? 1 : 0);
        return 0;
    }

    int IUI_Xaml_Data_ICollectionView_Abi.MoveCurrentTo(IntPtr item, byte* result) => Move(items.IndexOf(Boxing.UnboxObject(item)), result);
    int IUI_Xaml_Data_ICollectionView_Abi.MoveCurrentToPosition(int index, byte* result) => Move(index, result);
    int IUI_Xaml_Data_ICollectionView_Abi.MoveCurrentToFirst(byte* result) => Move(View.Count > 0 ? 0 : -1, result);
    int IUI_Xaml_Data_ICollectionView_Abi.MoveCurrentToLast(byte* result) => Move(View.Count - 1, result);
    int IUI_Xaml_Data_ICollectionView_Abi.MoveCurrentToNext(byte* result) => Move(Math.Min(View.CurrentPosition, View.Count) + 1, result);
    int IUI_Xaml_Data_ICollectionView_Abi.MoveCurrentToPrevious(byte* result) => Move(View.CurrentPosition - 1, result);
}

public unsafe partial class UI_Xaml_Data_CollectionViewSource
{
    int IUI_Xaml_Data_ICollectionViewSource_Abi.put_Source(IntPtr value)
    {
        var source = (CollectionViewSource)UnoObject!;
        source.Source = Boxing.UnboxObject(value);
        /* a list that has the view already was asked to select item 0 and would do so once there is one */
        if (source.View is { CurrentPosition: 0, Count: 0 } view) view.MoveCurrentToPosition(-1);
        return 0;
    }
}

public sealed class UI_Xaml_Data_CollectionViewGroup : ShimObject, IUI_Xaml_Data_ICollectionViewGroup_Abi
{
    public override string RuntimeClassName => "Windows.UI.Xaml.Data.ICollectionViewGroup";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(UI_Xaml_Data_ICollectionViewGroup_Vtbl.Iid, UI_Xaml_Data_ICollectionViewGroup_Vtbl.Vtbl, _ => true)];
}

/* what the application selects while it is told of a change stays (Tracker.Settle) */
public unsafe partial class UI_Xaml_Controls_Primitives_Selector
{
    int IUI_Xaml_Controls_Primitives_ISelector_Abi.put_SelectedIndex(int value)
    {
        CollectionViews.Chosen(((Selector)UnoObject!).ItemsSource);
        ((Selector)UnoObject!).SelectedIndex = value;
        return 0;
    }

    int IUI_Xaml_Controls_Primitives_ISelector_Abi.put_SelectedItem(IntPtr value)
    {
        CollectionViews.Chosen(((Selector)UnoObject!).ItemsSource);
        ((Selector)UnoObject!).SelectedItem = Boxing.UnboxObject(value);
        return 0;
    }
}

static class CollectionViews
{
    /* the list's own scroller: not one inside a row, when the list's template has none */
    static ScrollViewer? Scroller(Microsoft.UI.Xaml.DependencyObject o)
    {
        if (o is ScrollViewer found) return found;
        if (o is ItemsPresenter) return null;
        for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(o); i++)
            if (Scroller(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(o, i)) is { } inside) return inside;
        return null;
    }

    static readonly Type? viewType = typeof(CollectionViewSource).Assembly.GetType("Microsoft.UI.Xaml.Data.CollectionView");
    static readonly PropertyInfo? position = viewType?.GetProperty("CurrentPosition");
    static readonly FieldInfo? currentChanged = viewType?.GetField("CurrentChanged", BindingFlags.Instance | BindingFlags.NonPublic);

    /* Uno's indexer of a grouped view reads all items before this one */
    public static object? ItemAt(IObservableVector<object> groups, int index)
    {
        foreach (ICollectionViewGroup group in groups)
        {
            if (index < group.GroupItems.Count) return group.GroupItems[index];
            index -= group.GroupItems.Count;
        }
        throw new ArgumentOutOfRangeException(nameof(index));
    }

    /* the current position without an event: the current item is the same, or a list must not see the change */
    public static void SetPosition(ICollectionView view, int to)
    {
        if (view.GetType() == viewType && position?.SetMethod != null) position.SetValue(view, to);
        else Ccw.Log("collection view: not Uno's known class, its current position is not corrected");
    }

    public static bool SeveralItems(Selector list) => list is ListViewBase { SelectionMode: ListViewSelectionMode.Multiple or ListViewSelectionMode.Extended };

    static readonly PropertyInfo? silent = typeof(Selector).GetProperty("DisableRaiseSelectionChanged", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly Action<Selector, object[], object[]>? raise = typeof(Selector).GetMethod("InvokeSelectionChanged", BindingFlags.Instance | BindingFlags.NonPublic,
        [typeof(object[]), typeof(object[])])?.CreateDelegate<Action<Selector, object[], object[]>>();

    /* no SelectionChanged of the list until it is Silenced(list, false) */
    public static void Silenced(Selector list, bool on)
    {
        if (silent != null && raise != null) silent.SetValue(list, on);
        else if (on) Ccw.Log("selector: not Uno's known class, SelectionChanged is raised for each step of a change");
    }

    public static bool IsSilent(Selector list) => silent?.GetValue(list) is true;

    public static void RaiseSelectionChanged(Selector list, object[] removed, object[] added) => raise?.Invoke(list, removed, added);

    /* the lists that watch the view's current item: all that show it, but for those with IsSynchronizedWithCurrentItem="False" */
    static IEnumerable<Selector> Watching(ICollectionView view) =>
        (view.GetType() == viewType ? currentChanged?.GetValue(view) as Delegate : null)?.GetInvocationList().Select(d => d.Target).OfType<Selector>() ?? [];

    /* the lists whose selection is the view's current item */
    static IEnumerable<Selector> Lists(ICollectionView view) => Watching(view).Where(l => !SeveralItems(l));

    /* Every new source of a list comes through GetsSource, and the one it has already through SameSource: from the
     * application's code, a binding or a style. Called once, before there is a list. */
    public static void WatchSources()
    {
        var metadata = ItemsControl.ItemsSourceProperty.GetMetadata(typeof(ItemsControl));
        var changed = typeof(Microsoft.UI.Xaml.PropertyMetadata).GetProperty("PropertyChangedCallback");
        var coerce = typeof(Microsoft.UI.Xaml.PropertyMetadata).GetProperty("CoerceValueCallback", BindingFlags.Instance | BindingFlags.NonPublic);
        if (metadata?.PropertyChangedCallback is not { } uno || changed?.SetMethod == null || coerce?.SetMethod == null || coerce.GetValue(metadata) != null ||
            coerce.PropertyType.GetMethod("Invoke")?.GetParameters() is not { Length: 3 } parameters)
        {
            Ccw.Log("ItemsSource: not Uno's known property, the sources of lists are not corrected");
            return;
        }
        /* the third parameter has a type that only Uno can name; both are made before either is set */
        var same = typeof(CollectionViews).GetMethod(nameof(SameSource), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(parameters[2].ParameterType).CreateDelegate(coerce.PropertyType);
        Microsoft.UI.Xaml.PropertyChangedCallback gets = (o, e) => GetsSource((ItemsControl)o, e.OldValue, e.NewValue, () => uno(o, e));
        changed.SetValue(metadata, gets);
        coerce.SetValue(metadata, same);
    }

    /* The list the control has already: nothing happens, as on Windows. For Uno it is another one, as each reading of the
     * application's object makes a new NativeList. */
    static object? SameSource<T>(Microsoft.UI.Xaml.DependencyObject o, object? source, T precedence) =>
        source is NativeList given && o is ItemsControl { ItemsSource: NativeList had } && had.Pointer == given.Pointer ? had : source;

    /* A list gets another source. If that is a view, Uno selects its current item, with these corrections:
     * - a view without items has no current item (Uno's has 0, and the list selects the first item that comes);
     * - a list that can have several selected items does not follow the view's current item;
     * - the selection is cleared first, so the list does not keep an item of the view before that is at the same index;
     *   the new view has no current item meanwhile, and nobody is told. */
    static void GetsSource(ItemsControl list, object? before, object? source, Action uno)
    {
        if (list is ListViewBase rows) rows.RefreshOnCollectionChanged = false;     /* Tracker.NewRows set it for the view before */
        /* Windows shows a new source from its start; Uno keeps the scroll position */
        if (list is ListViewBase) Scroller(list)?.ChangeView(0, 0, null, true);
        var view = source as ICollectionView;
        if (list is Selector shown)
        {
            if (view != null && trackers.TryGetValue(view, out var tracker)) tracker.ShownBy(shown);
            (source as NativeList)?.ShownBy(shown);
            ListSelections.Watch(shown);
        }
        if (view is { CurrentPosition: 0, Count: 0 }) SetPosition(view, -1);
        int at = view?.CurrentPosition ?? -1;
        bool apart = at >= 0 && (at >= view!.Count || list is Selector { IsSynchronizedWithCurrentItem: null } several && SeveralItems(several));
        var selector = list is Selector { SelectedIndex: >= 0 } selected ? selected : null;
        int index = selector?.SelectedIndex ?? -1;
        var removed = selector == null ? [] : SelectedItems(selector);
        if (apart || at >= 0 && selector != null) SetPosition(view!, -1);
        if (selector != null) Silenced(selector, true);
        bool stays = false;
        try
        {
            if (selector != null) SelectsNothing(selector, before as ICollectionView);
            uno();
            if (at >= 0 && view!.CurrentPosition == -1) SetPosition(view, at);
            stays = removed.Length == 1 && index < list.Items.Count && removed[0].Equals(list.Items[index]);
            if (stays) Select();
        }
        finally { if (selector != null) Silenced(selector, false); }
        if (selector == null) return;
        /* The events come once the new items are there: a handler may select one of them, or set another source. As Windows 10
         * does it: the old item goes first, unless an equal one is in its place; then the view's current item comes, also
         * instead of one that the handler selected (WinUI's list follows the view only from then on). */
        if (!stays)
            try { raise?.Invoke(selector, removed, SelectedItems(selector)); }
            finally { if (ReferenceEquals(list.ItemsSource, source)) Select(); }
        else if (selector.SelectedIndex != index) raise?.Invoke(selector, removed, SelectedItems(selector));

        void Select()
        {
            if (at >= 0 && !apart && at < view!.Count && Lists(view).Contains(selector)) selector!.SelectedIndex = at;
        }
    }

    static object[] SelectedItems(Selector list) =>
        list is ListViewBase { SelectionMode: not ListViewSelectionMode.Single } rows ? rows.SelectedItems.ToArray() : list.SelectedItem is { } item ? [item] : [];

    /* A new source clears the selection (Selector::OnItemsSourceChanged of WinUI, MIT), and on Windows 10 the view that the
     * list leaves has no current item then. Uno keeps the selection when the selected item was not in the first group: the
     * list then has a selected item that is not in it. */
    static void SelectsNothing(Selector list, ICollectionView? before)
    {
        if (before != null && Lists(before).Contains(list)) before.MoveCurrentToPosition(-1);
        list.SelectedIndex = -1;
    }

    static readonly FieldInfo? itemsPath = viewType?.GetField("_itemsPath", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly Type? groupType = typeof(CollectionViewSource).Assembly.GetType("Microsoft.UI.Xaml.Data.CollectionViewGroup");

    /* Uno's grouped view empties its groups when its source is reset and never fills them again: the list stays empty, and
     * the next insert or remove fails. Its handler is the source's first (the view is made before a control gets it), so
     * the groups are there again when the control reads them. Any other handler is returned as it is. */
    public static NotifyCollectionChangedEventHandler? Refilling(NotifyCollectionChangedEventHandler? handler)
    {
        if (handler?.Target is not ICollectionView { CollectionGroups: { } groups } view) return handler;
        if (itemsPath == null || groupType == null || itemsPath.DeclaringType != view.GetType())
        {
            Ccw.Log("grouped view: not Uno's known class, its groups are not filled again after a reset");
            return handler;
        }
        return (sender, e) =>
        {
            handler(sender, e);
            if (e.Action != NotifyCollectionChangedAction.Reset || sender is not IEnumerable source) return;
            groups.Clear();
            foreach (var group in source) groups.Add(Activator.CreateInstance(groupType, group, itemsPath.GetValue(view))!);
        };
    }

    static readonly ConditionalWeakTable<ICollectionView, Tracker> trackers = new();

    /* the view was made over a list of the application; the list calls Settle after each of its changes */
    public static void Track(ICollectionView view) => trackers.GetValue(view, v => new Tracker(v));
    public static void Chosen(object? source) { if (source is ICollectionView view && trackers.TryGetValue(view, out var tracker)) tracker.Chosen(); }

    /* the lists that show the view */
    public static IEnumerable<Selector> Showing(ICollectionView view) => trackers.TryGetValue(view, out var tracker) ? tracker.Showing : [];

    /* each view has its turn, also when a handler of the application fails in the turn of one before it */
    public static void Settle(ICollectionView[] views)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        foreach (var view in views)
            try { if (trackers.TryGetValue(view, out var tracker)) tracker.Settle(); }
            catch (Exception e) { failure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e); }
        failure?.Throw();
    }

    /* Keeps the current item of a grouped view while groups and items come and go. Uno leaves that to the lists that show
     * the view, and they get it wrong: they take the sizes of groups after the change for those before it, do nothing when
     * a group is replaced, and find the selected item's group by an old index when an empty group came before it. */
    sealed class Tracker
    {
        readonly ICollectionView view;
        readonly List<int> sizes = [];      /* of the groups, before the change that is being reported */
        int? expected;                      /* the position once the lists have had their turn */
        /* the groups are being replaced as a whole: the position before, and the lists */
        (int At, List<(Selector List, int Index, object? Item)> Lists)? replaced;
        readonly List<WeakReference<Selector>> shown = [];

        public Tracker(ICollectionView view)
        {
            this.view = view;
            foreach (ICollectionViewGroup group in view.CollectionGroups) Follow(group);
            sizes.AddRange(view.CollectionGroups.Select(Size));
            view.CollectionGroups.VectorChanged += (_, e) => Groups(e.CollectionChange, (int)e.Index);
            if (view is { CurrentPosition: 0, Count: 0 }) SetPosition(view, -1);
        }

        public void ShownBy(Selector list)
        {
            shown.RemoveAll(w => !w.TryGetTarget(out var l) || l == list);
            shown.Add(new(list));
        }

        public IEnumerable<Selector> Showing => shown.Select(w => w.TryGetTarget(out var l) && l.ItemsSource == view ? l : null).OfType<Selector>();

        /* For an item that comes or goes Uno's list takes the index in the group for the index in the list: after the
         * first group it takes away other rows and keeps the removed one. Then all rows are made anew. */
        void NewRows(bool all)
        {
            foreach (var list in Showing.OfType<ListViewBase>()) list.RefreshOnCollectionChanged = all;
        }

        static int Size(object group) => ((ICollectionViewGroup)group).GroupItems.Count;

        void Follow(ICollectionViewGroup group)
        {
            group.GroupItems.VectorChanged += (_, e) => Items(group, e.CollectionChange, (int)e.Index);
            NativeList.Behind(group.GroupItems)?.Feeds(view);
        }

        void Groups(CollectionChange change, int index)
        {
            NewRows(false);
            int at = expected ?? view.CurrentPosition;
            if (change == CollectionChange.Reset)
            {
                sizes.Clear();
                expected = -1;
                ListSelections.Reset(Showing);
                replaced ??= (at, Selections());        /* Refilling clears the groups once more */
                return;
            }
            int start = sizes.Take(index).Sum(), gone = 0, added = 0;
            if (change != CollectionChange.ItemInserted)
            {
                gone = sizes[index];
                sizes.RemoveAt(index);
            }
            if (change != CollectionChange.ItemRemoved)
            {
                var group = (ICollectionViewGroup)view.CollectionGroups[index];
                Follow(group);
                added = Size(group);
                sizes.Insert(index, added);
            }
            if (replaced == null) ListSelections.Edit(Showing, start, gone, added);     /* else the groups are only filled again */
            expected = at < start ? at : at < start + gone ? -1 : at - gone + added;
            if (expected >= 0) SetPosition(view, expected.Value);
        }

        void Items(ICollectionViewGroup group, CollectionChange change, int item)
        {
            int index = 0;
            foreach (var g in view.CollectionGroups)
            {
                if (ReferenceEquals(g, group)) break;
                index++;
            }
            if (index == sizes.Count) return;       /* the group has left the view */
            int at = view.CurrentPosition, start = sizes.Take(index).Sum(), before = sizes[index];
            sizes[index] = Size(group);
            NewRows(index > 0);     /* also when the groups before it are empty: the rows are kept by group */
            if (change == CollectionChange.Reset) ListSelections.Reset(Showing);
            else ListSelections.Edit(Showing, start + item, change == CollectionChange.ItemInserted ? 0 : 1, change == CollectionChange.ItemRemoved ? 0 : 1);
            if (change == CollectionChange.Reset && Selections() is { Count: > 0 } lists)
            {
                var (current, selected) = AfterReset(at, lists);
                view.MoveCurrentToPosition(selected);
                if (current != selected) SetPosition(view, current);
                return;
            }
            if (at < start) return;
            if (change == CollectionChange.ItemInserted && at >= start + item) SetPosition(view, at + 1);
            else if (change == CollectionChange.ItemRemoved && at > start + item) SetPosition(view, at - 1);
            else if (change == CollectionChange.Reset)      /* without a list the current item stays */
                SetPosition(view, at >= start + before ? at - before + sizes[index] : view.Count > 0 ? 0 : -1);
        }

        List<(Selector List, int Index, object? Item)> Selections() => Lists(view).Select(l => (l, l.SelectedIndex, (object?)l.SelectedItem)).ToList();

        /* The view's current item and the selected index of its lists after a reset, in two steps, as in WinUI (MIT) and in
         * the recordings of Windows 10:
         * - a list keeps its selected item only if an equal one is at the list's index (Selector::NotifyOfSourceChanged);
         * - if the view still has a current item then, it looks for that very object with the application's IndexOf, and
         *   takes its first item when that one is gone (CollectionView::ProcessCollectionChange). A list follows only to an
         *   item that does not equal the selected one (Selector::OnCurrentChanged). */
        (int Current, int Selected) AfterReset(int at, List<(Selector List, int Index, object? Item)> lists)
        {
            if (at < 0 || view.Count == 0) return (-1, -1);
            if (lists.Count == 0) return (0, 0);        /* the old item is not known here */
            foreach (var (_, index, old) in lists)
                if (old == null || index < 0 || index >= view.Count || !old.Equals(ItemAt(view.CollectionGroups, index))) return (-1, -1);
            var (_, selected, item) = lists[0];
            int start = 0;
            foreach (ICollectionViewGroup group in view.CollectionGroups)
            {
                int found = NativeList.Behind(group.GroupItems) is { } own ? own.IndexOfObject(item!) : group.GroupItems.IndexOf(item!);
                if (found >= 0) return (start + found, selected);
                start += group.GroupItems.Count;
            }
            return (0, item!.Equals(ItemAt(view.CollectionGroups, 0)) ? selected : 0);
        }

        public void Chosen() => expected = null;

        public void Settle()
        {
            var (before, to) = (replaced, expected);
            (replaced, expected) = (null, null);
            if (to is { } at) Place(at, before);
        }

        void Place(int at, (int At, List<(Selector List, int Index, object? Item)> Lists)? before)
        {
            int current = at;
            if (before is { } b) (current, at) = AfterReset(b.At, b.Lists);
            if (view.CurrentPosition != at) view.MoveCurrentToPosition(at);
            if (view.CurrentPosition != at) return;
            foreach (var list in Lists(view).ToList())
                if (list.SelectedIndex != (at < view.Count ? at : -1)) list.SelectedIndex = at < view.Count ? at : -1;
            if (current != at) SetPosition(view, current);
        }
    }
}
