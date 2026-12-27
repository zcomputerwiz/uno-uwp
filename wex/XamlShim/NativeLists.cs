// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The application's own collections as .NET lists for Uno (ItemsSource, MenuItemsSource): a .NET Native collection
// is an IBindableVector (and IBindableObservableVector), a C++/CX one an IVector<Object> (and IObservableVector<Object>);
// both have the same vtable for what is read here (GetAt 6, get_Size 7, IndexOf 9, SetAt 10, InsertAt 11, RemoveAt 12,
// Append 13, Clear 15). A list of C#/WinRT's (ObservableCollection) is an IBindableVector too and reports with
// INotifyCollectionChanged. Changes are reported to Uno item by item, as the application reports them.
using System.Collections;
using System.Collections.Specialized;
using System.Runtime.InteropServices;

namespace XamlShim.Abi;

public sealed unsafe partial class NativeList : IList, INotifyCollectionChanged
{
    public static readonly Guid IID_IBindableVector = new("393de7de-6fd0-4c0d-bb71-47244a113e93");
    static readonly Guid IID_IBindableObservableVector = new("fe1eb536-7e7f-4f90-ac9a-474984aae512");
    static readonly Guid IID_BindableVectorChangedEventHandler = new("624cd4e1-d007-43b1-9c03-af4d3e6258c4");
    public static readonly Guid IID_IVectorObject = PInterface.Iid("pinterface({913337e9-11a1-4345-a3a2-4e7f956e222d};cinterface(IInspectable))");
    static readonly Guid IID_IObservableVectorObject = PInterface.Iid("pinterface({5917eb53-50b4-4a0d-b309-65862b3f1dbc};cinterface(IInspectable))");
    static readonly Guid IID_IVectorChangedEventArgs = new("575933df-34fe-4480-af15-07691f3d5d9b");
    static readonly Guid IID_INotifyCollectionChanged = new("28b167d5-1a31-465b-9b25-d5c3ae686c40");
    static readonly Guid IID_NotifyCollectionChangedEventHandler = new("ca10b37c-f382-4591-8557-5e24965279b0");
    static readonly Guid IID_INotifyCollectionChangedEventArgs = new("4cf68d33-e3f2-4964-b85e-945b4f7e2f21");
    static readonly Guid IID_VectorChangedObject = PInterface.Iid("pinterface({0c051752-9fbf-4c70-aa0c-0e4c82d9a761};cinterface(IInspectable))");

    public readonly IntPtr Pointer;      /* the vector interface, AddRef'd */
    readonly bool bindable;
    NotifyCollectionChangedEventHandler? changed;
    List<Microsoft.UI.Xaml.Data.ICollectionView>? grouped;         /* the grouped views over this list */
    readonly List<WeakReference<Microsoft.UI.Xaml.Data.ICollectionView>> fed = [];         /* the views with a group of these items */
    readonly List<WeakReference<Microsoft.UI.Xaml.Controls.Primitives.Selector>> shown = [];        /* the lists that show it without a view */
    bool subscribed;
    int known;                           /* the size after the last change reported */

    NativeList(IntPtr vector, bool bindable) { Pointer = vector; this.bindable = bindable; }
    ~NativeList() { Ccw.ComRelease(Pointer); }
    public override string ToString() => NativeObjects.Text(Pointer);

    /* a list over p when it is one of the application's vectors, or null */
    public static NativeList? From(IntPtr p)
    {
        if (Ccw.QueryInterface(p, IID_IBindableVector, out var v) >= 0) return new NativeList(v, true);
        if (Ccw.QueryInterface(p, IID_IVectorObject, out v) >= 0) return new NativeList(v, false);
        return null;
    }

    IntPtr* Vtbl => *(IntPtr**)Pointer;

    static void Check(int hr)
    {
        if (hr == unchecked((int)0x8000000B)) throw new ArgumentOutOfRangeException();
        Marshal.ThrowExceptionForHR(hr);
    }

    public int Count
    {
        get
        {
            uint size;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl[7])(Pointer, &size));
            return (int)size;
        }
    }

    public object? this[int index]
    {
        get => Read(index, &Boxing.UnboxObject);
        set => WithItem(value, item => ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Vtbl[10])(Pointer, (uint)index, item));
    }

    object? Read(int index, delegate*<IntPtr, object?> unbox)
    {
        IntPtr item;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl[6])(Pointer, (uint)index, &item));
        try { return unbox(item); }
        finally { if (item != IntPtr.Zero) Ccw.ComRelease(item); }
    }

    void WithItem(object? value, Func<IntPtr, int> call)
    {
        var item = Boxing.BoxObject(value);
        try { Check(call(item)); }
        finally { if (item != IntPtr.Zero) Ccw.ComRelease(item); }
    }

    int Find(IntPtr item)
    {
        uint index;
        byte found;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, byte*, int>)Vtbl[9])(Pointer, item, &index, &found));
        return found != 0 ? (int)index : -1;
    }

    public int IndexOf(object? value)
    {
        /* a value read from the list: the application's own object. (Uno asks this way for the selected item and for an
         * item's container, for every row in some paths.) */
        var item = Boxing.OriginOf(value);
        if (item != IntPtr.Zero)
            try { if (Find(item) is var at and >= 0) return at; }
            finally { Ccw.ComRelease(item); }
        item = Boxing.Box(value);
        try { if (Find(item) is var at and >= 0) return at; }
        finally { if (item != IntPtr.Zero) Ccw.ComRelease(item); }
        /* A string or a number was boxed anew for the call, and a C++/CX vector of objects looks for the same object:
         * look for an equal value. */
        if (value is string or ValueType)
            for (int i = 0, n = Count; i < n; i++)
                if (value.Equals(Read(i, &Boxing.Unbox))) return i;
        return -1;
    }

    /* where the application's list finds this very object; an equal value made anew is for the list to judge */
    public int IndexOfObject(object value)
    {
        int at = -1;
        WithItem(value, item => { at = Find(item); return 0; });
        return at;
    }

    /* the list behind the items of a group of a view, which Uno wraps */
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, NativeList> wrapped = new();
    public static NativeList? Behind(object items) => wrapped.TryGetValue(items, out var list) ? list : null;

    public bool Contains(object? value) => IndexOf(value) >= 0;
    public void Insert(int index, object? value) =>
        WithItem(value, item => ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Vtbl[11])(Pointer, (uint)index, item));
    public void RemoveAt(int index) => Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Vtbl[12])(Pointer, (uint)index));
    public int Add(object? value)
    {
        WithItem(value, item => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtbl[13])(Pointer, item));
        return Count - 1;
    }
    public void Remove(object? value) { if (IndexOf(value) is var i and >= 0) RemoveAt(i); }
    public void Clear() => Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl[15])(Pointer));

    public bool IsFixedSize => false;
    public bool IsReadOnly => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public void CopyTo(Array array, int index) { for (int i = 0; i < Count; i++) array.SetValue(this[i], index + i); }
    public IEnumerator GetEnumerator() { for (int i = 0, n = Count; i < n; i++) yield return this[i]; }

    /* An IVectorChangedEventArgs as .NET's event arguments. The old item is not known; Uno only counts the old items, as
     * in its own conversion. A change that does not fit the size of the list (reported late, or several at once) is a
     * reset. */
    NotifyCollectionChangedEventArgs Change(IntPtr args)
    {
        int before = known, change = 0;
        uint index = 0;
        known = Count;
        if (args != IntPtr.Zero && Ccw.QueryInterface(args, IID_IVectorChangedEventArgs, out var e) >= 0)
        {
            var vtbl = *(IntPtr**)e;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vtbl[6])(e, &change) < 0 ||
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)vtbl[7])(e, &index) < 0) change = 0;
            Ccw.ComRelease(e);
        }
        else if (args != IntPtr.Zero && Ccw.QueryInterface(args, IID_INotifyCollectionChangedEventArgs, out e) >= 0)
        {
            /* Add 0, Remove 1, Replace 2 as the above; a move, several items at once (the size tells) and a reset are a reset */
            var vtbl = *(IntPtr**)e;
            int action, at = -1;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vtbl[6])(e, &action) >= 0 && action is >= 0 and <= 2 &&
                ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vtbl[action == 1 ? 10 : 9])(e, &at) >= 0 && at >= 0) (change, index) = (action + 1, (uint)at);
            Ccw.ComRelease(e);
        }
        return change switch
        {
            1 when known == before + 1 && index < known =>        /* ItemInserted */
                new(NotifyCollectionChangedAction.Add, this[(int)index], (int)index),
            2 when known == before - 1 && index < before =>       /* ItemRemoved */
                new(NotifyCollectionChangedAction.Remove, (object?)null, (int)index),
            3 when known == before && index < known =>            /* ItemChanged */
                new(NotifyCollectionChangedAction.Replace, this[(int)index], null, (int)index),
            _ => new(NotifyCollectionChangedAction.Reset),
        };
    }

    public void Feeds(Microsoft.UI.Xaml.Data.ICollectionView view)
    {
        fed.RemoveAll(w => !w.TryGetTarget(out var v) || v == view);
        fed.Add(new(view));
    }

    public void ShownBy(Microsoft.UI.Xaml.Controls.Primitives.Selector list)
    {
        shown.RemoveAll(w => !w.TryGetTarget(out var l) || l == list);
        shown.Add(new(list));
    }

    /* Uno's paths for one item index its own state with the change's index, and throw when that is out of step with the
     * list. The application's own Append or RemoveAt would fail then; a reset puts Uno's state right. */
    void Relay(IntPtr args)
    {
        if (changed == null) return;
        var change = Change(args);
        var direct = shown.Select(w => w.TryGetTarget(out var l) && ReferenceEquals(l.ItemsSource, this) ? l : null).OfType<Microsoft.UI.Xaml.Controls.Primitives.Selector>().ToList();
        var views = (grouped ?? []).Concat(fed.Select(w => w.TryGetTarget(out var v) ? v : null).OfType<Microsoft.UI.Xaml.Data.ICollectionView>());
        ListSelections.Open? open = null;
        try
        {
            open = ListSelections.Begin(direct.Concat(views.SelectMany(CollectionViews.Showing)));
            if (change.Action == NotifyCollectionChangedAction.Reset) ListSelections.Reset(direct);
            else ListSelections.Edit(direct, Math.Max(change.NewStartingIndex, change.OldStartingIndex), change.OldItems?.Count ?? 0, change.NewItems?.Count ?? 0);
            changed?.Invoke(this, change);
        }
        catch (Exception e) when (change.Action != NotifyCollectionChangedAction.Reset)
        {
            Ccw.Log($"{change.Action} at {Math.Max(change.NewStartingIndex, change.OldStartingIndex)} of a list failed, reset instead: {e}");
            changed?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
        finally      /* also when a handler fails: the lists are silent until then */
        {
            if (open is { } opened) ListSelections.Quiet(opened);
            try { if (grouped != null) CollectionViews.Settle(grouped.ToArray()); }
            finally { if (open is { } opened2) ListSelections.End(opened2); }
        }
    }

    /* the application's VectorChanged, relayed once something listens */
    public event NotifyCollectionChangedEventHandler? CollectionChanged
    {
        add
        {
            if (changed == null) known = Count;
            changed += CollectionViews.Refilling(value);
            if (value?.Target is Windows.Foundation.Collections.IObservableVector<object> wrapper) wrapped.AddOrUpdate(wrapper, this);
            if (value?.Target is Microsoft.UI.Xaml.Data.ICollectionView { CollectionGroups: not null } view)
            {
                (grouped ??= []).Add(view);
                CollectionViews.Track(view);
            }
            if (subscribed) return;
            subscribed = true;
            var (observable, handlerIid) = bindable ? (IID_IBindableObservableVector, IID_BindableVectorChangedEventHandler)
                                                    : (IID_IObservableVectorObject, IID_VectorChangedObject);
            if (Ccw.QueryInterface(Pointer, observable, out var o) < 0)
            {
                handlerIid = IID_NotifyCollectionChangedEventHandler;
                if (Ccw.QueryInterface(Pointer, IID_INotifyCollectionChanged, out o) < 0) return;
            }
            var handler = Ccw.Get(new NativeDelegate(handlerIid, (_, args) => Relay(args)), handlerIid);
            long token;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)(*(IntPtr**)o)[6])(o, handler, &token);
            if (hr < 0) Ccw.Log($"VectorChanged: {hr:x8}");
            Ccw.ComRelease(handler);
            Ccw.ComRelease(o);
        }
        remove { changed -= value; }
    }
}
