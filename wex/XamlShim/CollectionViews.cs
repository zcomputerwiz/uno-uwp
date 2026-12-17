// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// CollectionViewSource.View and its groups (grouped lists): Uno's CollectionView and CollectionViewGroup, which are
// internal classes, as ICollectionView (with IVector<Object> over the items of all groups) and ICollectionViewGroup.
using System.Collections;
using System.Collections.Specialized;
using System.Reflection;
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
        ICollectionView View => (ICollectionView)Owner!.UnoObject!;

        public int Count => View.Count;
        public object? this[int index]
        {
            get => index >= 0 && index < Count ? View[index] : throw new ArgumentOutOfRangeException(nameof(index));
            set => View[index] = value!;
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
        public void Insert(int index, object? item) => View.Insert(index, item!);
        public void RemoveAt(int index) => View.RemoveAt(index);
        public void Add(object? item) => View.Add(item!);
        public void Clear() => View.Clear();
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
        *result = at >= 0 && at < View.Count ? Boxing.BoxObject(View[at]) : IntPtr.Zero;
        return 0;
    }

    int IUI_Xaml_Data_ICollectionView_Abi.MoveCurrentTo(IntPtr item, byte* result)
    {
        *result = (byte)(View.MoveCurrentToPosition(items.IndexOf(Boxing.UnboxObject(item))) ? 1 : 0);
        return 0;
    }
}

public sealed class UI_Xaml_Data_CollectionViewGroup : ShimObject, IUI_Xaml_Data_ICollectionViewGroup_Abi
{
    public override string RuntimeClassName => "Windows.UI.Xaml.Data.ICollectionViewGroup";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(UI_Xaml_Data_ICollectionViewGroup_Vtbl.Iid, UI_Xaml_Data_ICollectionViewGroup_Vtbl.Vtbl, _ => true)];
}

public unsafe partial class UI_Xaml_Controls_ItemsControl
{
    int IUI_Xaml_Controls_IItemsControl_Abi.put_ItemsSource(IntPtr value)
    {
        CollectionViews.SetSource((Microsoft.UI.Xaml.Controls.ItemsControl)UnoObject!, Boxing.UnboxObject(value));
        return 0;
    }
}

static class CollectionViews
{
    /* A list with a selected item clears its selection when it already has the new source; if that is a view, Uno makes
     * "none" its current item and selects that. On Windows the view keeps its current item and the list selects it. */
    public static void SetSource(Microsoft.UI.Xaml.Controls.ItemsControl list, object? source)
    {
        int at = (source as ICollectionView)?.CurrentPosition ?? -1;
        list.ItemsSource = source;
        if (at >= 0 && source is ICollectionView { CurrentPosition: -1 } view) view.MoveCurrentToPosition(at);
    }

    static readonly FieldInfo? itemsPath = typeof(CollectionViewSource).Assembly.GetType("Microsoft.UI.Xaml.Data.CollectionView")?
        .GetField("_itemsPath", BindingFlags.Instance | BindingFlags.NonPublic);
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

    /* The current item of a grouped view, which a list follows with its selection, where groups leave the source of the
     * view: Uno's list moves by the size of the group that is in their place afterwards, so to another item. Returns what
     * to do once the list has had its turn. */
    public static Action? Leaving(ICollectionView view, NotifyCollectionChangedEventArgs e)
    {
        if (e is not { Action: NotifyCollectionChangedAction.Remove, OldItems.Count: var count } || view.CurrentPosition < 0) return null;
        int at = view.CurrentPosition, start = 0, gone = 0, index = 0;
        foreach (ICollectionViewGroup group in view.CollectionGroups)
        {
            if (index < e.OldStartingIndex) start += group.GroupItems.Count;
            else if (index < e.OldStartingIndex + count) gone += group.GroupItems.Count;
            index++;
        }
        int expected = at < start ? at : at < start + gone ? -1 : at - gone;
        return () => { if (view.CurrentPosition != expected) view.MoveCurrentToPosition(expected); };
    }

    /* A group whose items are reset (cleared, replaced): Windows has no current item afterwards. Uno's list keeps its
     * position, where now another item is, and the old item as the selected one. */
    public static void FollowGroups(ICollectionView view)
    {
        void Follow(ICollectionViewGroup group) => group.GroupItems.VectorChanged += (_, e) =>
        {
            if (e.CollectionChange == CollectionChange.Reset && view.CurrentPosition >= 0) view.MoveCurrentToPosition(-1);
        };
        foreach (ICollectionViewGroup group in view.CollectionGroups) Follow(group);
        view.CollectionGroups.VectorChanged += (groups, e) =>
        {
            if (e.CollectionChange is CollectionChange.ItemInserted or CollectionChange.ItemChanged) Follow((ICollectionViewGroup)groups[(int)e.Index]);
        };
    }
}
