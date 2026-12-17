// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Self-test of NativeList's change notifications, with an application's observable vector made of plain vtables.
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Data;

namespace XamlShim.Abi;

static unsafe class NativeListTest
{
    const int E_NOINTERFACE = unchecked((int)0x80004002);
    static uint size, index;
    static int reads;                                    /* calls of GetAt */
    static int change;
    static IntPtr vector, observable, args, handler;
    static readonly IntPtr[] items = new IntPtr[2];      /* strings, as the application boxed them; null beyond */

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryInterface(IntPtr self, Guid* iid, IntPtr* result)
    {
        *result = *iid == NativeList.IID_IBindableVector ? vector
                : *iid == new Guid("fe1eb536-7e7f-4f90-ac9a-474984aae512") ? observable        /* IBindableObservableVector */
                : *iid == Ccw.IID_IUnknown && self == model ? model
                : *iid == Iids.UI_Xaml_Data_ICustomPropertyProvider && self == model ? model
                : *iid == new Guid("575933df-34fe-4480-af15-07691f3d5d9b") ? args : IntPtr.Zero; /* IVectorChangedEventArgs */
        return *result != IntPtr.Zero ? 0 : E_NOINTERFACE;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static uint Count(IntPtr self) => 1;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int GetAt(IntPtr self, uint at, IntPtr* item) { reads++; *item = at < items.Length ? items[at] : IntPtr.Zero; if (*item != IntPtr.Zero) Marshal.AddRef(*item); return at < size ? 0 : unchecked((int)0x8000000B); }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int GetSize(IntPtr self, uint* result) { *result = size; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int GetChange(IntPtr self, int* result) { *result = change; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int GetIndex(IntPtr self, uint* result) { *result = index; return 0; }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int AddVectorChanged(IntPtr self, IntPtr h, long* token)
    {
        Marshal.AddRef(h);
        handler = h;
        *token = 1;
        return 0;
    }

    /* as C++/CX's Vector<Object^>: the same object, not an equal one */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int IndexOf(IntPtr self, IntPtr item, uint* result, byte* found)
    {
        int at = Array.IndexOf(items, item);
        *found = (byte)(at >= 0 ? 1 : 0);
        *result = at >= 0 ? (uint)at : 0;
        return 0;
    }

    /* an object whose only member is its vtable: IUnknown, three empty slots, then two methods, GetView and IndexOf */
    static IntPtr Make(IntPtr first, IntPtr second)
    {
        var o = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(NativeListTest), sizeof(IntPtr) * 11);
        o[0] = (IntPtr)(o + 1);
        o[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
        o[2] = o[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Count;
        o[7] = first;
        o[8] = second;
        o[10] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, byte*, int>)&IndexOf;
        return (IntPtr)o;
    }

    /* a [Bindable] object of the application with one property of type Object */
    static IntPtr model, property, held;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int NoName(IntPtr self, IntPtr* name) { *name = IntPtr.Zero; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int GetProperty(IntPtr self, IntPtr name, IntPtr* result) { *result = property; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int GetHeld(IntPtr self, IntPtr target, IntPtr* value) { *value = held; if (held != IntPtr.Zero) Marshal.AddRef(held); return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int SetHeld(IntPtr self, IntPtr target, IntPtr value) { held = value; return 0; }

    static void Set(IntPtr o, int slot, IntPtr method) => ((IntPtr*)o)[1 + slot] = method;

    /* the application changes its list: what its call gets back from the handler */
    static int Report(int what, uint at, uint newSize)
    {
        (change, index, size) = (what, at, newSize);
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)(*(IntPtr**)handler)[3])(handler, vector, args);
    }

    public static void Run(Action<bool, string> check)
    {
        vector = Make((IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)&GetAt, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetSize);
        observable = Make((IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)&AddVectorChanged, IntPtr.Zero);
        args = Make((IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetChange, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetIndex);
        size = 2;

        var got = new List<string>();
        var fail = false;
        NotifyCollectionChangedEventHandler listener = (_, e) =>
        {
            got.Add($"{e.Action} {Math.Max(e.NewStartingIndex, e.OldStartingIndex)}");
            if (fail && e.Action != NotifyCollectionChangedAction.Reset) throw new ArgumentOutOfRangeException();
        };
        string Got() { var s = string.Join(", ", got); got.Clear(); return s; }

        var list = NativeList.From(vector)!;
        list.CollectionChanged += listener;
        int hr = Report(1, 1, 3) | Report(2, 0, 2) | Report(3, 1, 2);
        check(hr == 0 && got.SequenceEqual(["Add 1", "Remove 0", "Replace 1"]), $"a list's changes go on one by one: {Got()}");
        hr = Report(1, 0, 4) | Report(1, 9, 5) | Report(0, 0, 0);
        check(hr == 0 && got.SequenceEqual(["Reset -1", "Reset -1", "Reset -1"]), $"a change that does not fit the list is a reset: {Got()}");
        fail = true;
        hr = Report(1, 0, 1);
        check(hr == 0 && got.SequenceEqual(["Add 0", "Reset -1"]), $"a listener that fails on a change gets a reset, the application no error: {hr:x8}, {Got()}");
        fail = false;
        list.CollectionChanged -= listener;
        hr = Report(1, 1, 2);
        list.CollectionChanged += listener;
        hr |= Report(1, 2, 3);
        check(hr == 0 && got.SequenceEqual(["Add 2"]), $"changes nobody listened to do not cost a reset: {Got()}");
        items[0] = Boxing.Box("one");
        items[1] = Boxing.Box("two");
        size = 2;
        check(list.IndexOf("two") == 1 && list.IndexOf("three") == -1 && list.Contains("one"), "a string is found in a list that compares objects");
        items[0] = Boxing.Box("same");
        items[1] = Boxing.Box("same");
        object? first = list[0], second = list[1];
        reads = 0;
        int at0 = list.IndexOf(first), at1 = list.IndexOf(second);
        check(at0 == 0 && at1 == 1 && reads == 0, $"equal strings of a list are told apart, without reading it: {at0}, {at1}, {reads} reads");
        var own = Boxing.BoxObject(second);
        var boxed = Boxing.Box(second);
        check(own == items[1] && boxed != items[1], "an item is given back as the application's own object, and as a reference only where one is expected");
        Ccw.ComRelease(own);
        Ccw.ComRelease(boxed);
        var tagged = new Microsoft.UI.Xaml.Controls.ListView { Tag = Boxing.UnboxObject(items[0]) };
        IntPtr tag = IntPtr.Zero, element = Ccw.Get(Shim.For(tagged), Iids.UI_Xaml_IFrameworkElement);
        UI_Xaml_IFrameworkElement_Call.get_Tag(element, &tag);
        check(tag == items[0], "a property gives back the object that was set");
        Ccw.ComRelease(tag);

        UI_Xaml_IFrameworkElement_Call.put_DataContext(element, items[1]);
        UI_Xaml_IFrameworkElement_Call.get_DataContext(element, &tag);
        check(tag == items[1], "DataContext gives back the object that was set");
        Ccw.ComRelease(tag);

        model = Make(IntPtr.Zero, IntPtr.Zero);
        property = Make(IntPtr.Zero, IntPtr.Zero);
        Set(model, 4, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&NoName);
        Set(model, 6, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)&GetProperty);      /* GetCustomProperty */
        Set(property, 8, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)&GetHeld);       /* ICustomProperty.GetValue, SetValue */
        Set(property, 9, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)&SetHeld);
        items[1] = Boxing.Box("other");         /* Uno does not write an equal value back */
        held = items[0];
        tagged.SetBinding(Microsoft.UI.Xaml.FrameworkElement.TagProperty,
            new Binding { Source = NativeObject.For(model), Path = new Microsoft.UI.Xaml.PropertyPath("Chosen"), Mode = BindingMode.TwoWay });
        UI_Xaml_IFrameworkElement_Call.get_Tag(element, &tag);
        check(tag == items[0], "a binding gives the property the application's object");
        if (tag != IntPtr.Zero) Ccw.ComRelease(tag);
        UI_Xaml_IFrameworkElement_Call.put_Tag(element, items[1]);
        check(held == items[1], "and gives the application its object back");
        Ccw.ComRelease(element);
        items[0] = Boxing.Box(7);
        items[1] = Boxing.Box(7);
        (first, second) = (list[0], list[1]);
        (reads, at0, at1) = (0, list.IndexOf(first), list.IndexOf(second));
        check(at0 == 0 && at1 == 1 && reads == 0 && list.IndexOf(7) == 0, $"equal numbers too: {at0}, {at1}");
        items[1] = Boxing.Box(7);
        check(list.IndexOf(second) == 0, "a value whose object left the list is found by its value");

        /* a grouped view: its groups after a reset, and a change after it */
        (items[0], items[1], size) = (Boxing.Box("a"), Boxing.Box("bc"), 2);
        var view = new CollectionViewSource { IsSourceGrouped = true, Source = list }.View;
        string Groups() => string.Join(" ", view.CollectionGroups.Select(g => ((ICollectionViewGroup)g).Group));
        var atReset = "";
        list.CollectionChanged += (_, _) => atReset = Groups();
        hr = Report(0, 0, 2);
        check(hr == 0 && atReset == "a bc" && view.Count == 3, $"a grouped view has its groups again after a reset: {atReset}, {view.Count} items");
        items[0] = Boxing.Box("d");
        hr = Report(3, 0, 2) | Report(2, 1, 1);
        check(hr == 0 && Groups() == "d", $"and follows the changes after it: {Groups()}");

        /* a list over it keeps its selected item when a group before that one leaves */
        (items[0], items[1]) = (Boxing.Box("ab"), Boxing.Box("cde"));
        hr = Report(0, 0, 2);
        var follower = new Microsoft.UI.Xaml.Controls.ListView { ItemsSource = view, SelectedIndex = 3 };
        var was = follower.SelectedItem;
        items[0] = items[1];
        hr |= Report(2, 0, 1);
        check(hr == 0 && was is 'd' && follower.SelectedItem is 'd' && follower.SelectedIndex == 1 && view.CurrentPosition == 1,
              $"the selected item stays when a group before it leaves: {was} at 3, {follower.SelectedItem} at {follower.SelectedIndex}");
        (items[0], items[1]) = (Boxing.Box("ab"), Boxing.Box("cde"));
        hr = Report(1, 0, 2);
        int there = follower.SelectedIndex;
        items[0] = Boxing.Box("x");
        hr |= Report(3, 0, 2);
        check(hr == 0 && there == 3 && follower.SelectedItem is 'd' && follower.SelectedIndex == 2 && view.CurrentPosition == 2,
              $"and when it is replaced with a smaller one: {follower.SelectedItem} at {follower.SelectedIndex}");
        hr = Report(0, 0, 2);
        check(hr == 0 && follower.SelectedItem is 'd' && follower.SelectedIndex == 2 && view.CurrentPosition == 2,
              $"and when all groups are replaced with the same: {follower.SelectedItem} at {follower.SelectedIndex}");
        int events = 0;
        Microsoft.UI.Xaml.Controls.SelectionChangedEventHandler refresh = (_, _) => { if (++events < 20) Report(0, 0, 2); };
        follower.SelectionChanged += refresh;
        hr = Report(0, 0, 2);
        int quiet = events;
        follower.SelectedIndex = 1;
        follower.SelectionChanged -= refresh;
        check(hr == 0 && quiet == 0 && events == 1 && follower.SelectedIndex == 1, $"a handler that replaces all groups again is not told of it: {quiet}, then {events} events, {follower.SelectedIndex}");
        follower.SelectedIndex = 2;
        Microsoft.UI.Xaml.Controls.SelectionChangedEventHandler failing = (_, e) => { events++; if (e.AddedItems.Count == 0) throw new InvalidOperationException(); };
        follower.SelectionChanged += failing;
        events = 0;
        items[0] = Boxing.Box("y");
        items[1] = Boxing.Box("zzz");
        Report(0, 0, 2);
        follower.SelectedIndex = 2;
        follower.SelectionChanged -= failing;
        check(events == 2 && follower.SelectedIndex == 2, $"a handler that fails does not leave the list silent: {events} events");
        (items[0], items[1]) = (Boxing.Box("x"), Boxing.Box("cde"));
        follower.SelectedIndex = 0;
        Report(0, 0, 2);
        follower.SelectedIndex = 2;
        var several = new Microsoft.UI.Xaml.Controls.ListView { SelectionMode = Microsoft.UI.Xaml.Controls.ListViewSelectionMode.Multiple };
        several.ItemsSource = view;
        check(several.SelectedItems.Count == 0 && view.CurrentPosition == 2, $"a list for several selected items starts without one: {several.SelectedItems.Count}, {view.CurrentPosition}");

        var alone = new CollectionViewSource { IsSourceGrouped = true, Source = list }.View;
        alone.MoveCurrentToPosition(2);
        int stood = alone.CurrentPosition;
        hr = Report(0, 0, 2);
        check(hr == 0 && stood == 2 && alone.CurrentPosition == 0, $"a view without a list has its first item as the current one when all groups are replaced: {stood}, then {alone.CurrentPosition}");

        /* a two-way binding may write the old item back while the groups are empty: Uno refuses it and raises events again */
        events = 0;
        follower.SelectedIndex = 2;
        Windows.Foundation.Collections.VectorChangedEventHandler<object> back = (_, e) =>
        {
            if (e.CollectionChange == Windows.Foundation.Collections.CollectionChange.Reset) follower.SelectedItem = "not there";
        };
        view.CollectionGroups.VectorChanged += back;
        follower.SelectionChanged += refresh;
        hr = Report(0, 0, 2);
        follower.SelectionChanged -= refresh;
        view.CollectionGroups.VectorChanged -= back;
        check(hr == 0 && events == 0 && follower.SelectedIndex == 2, $"nor when an item is refused while the groups are empty: {events} events, {follower.SelectedIndex}");

        /* two views of the same groups */
        var beside = new Microsoft.UI.Xaml.Controls.ListView { ItemsSource = alone, SelectedIndex = 2 };
        int others = 0;
        beside.SelectionChanged += (_, _) => others++;
        follower.SelectionChanged += failing;
        (items[0], items[1]) = (Boxing.Box("y"), Boxing.Box("zzz"));
        Report(0, 0, 2);
        follower.SelectionChanged -= failing;
        int cleared = beside.SelectedIndex, told = others;
        beside.SelectedIndex = 1;
        check(cleared == -1 && told == 1 && others == 2, $"a handler that fails does not keep another view of the groups from its turn: {cleared}, {told}, then {others} events");
        (items[0], items[1]) = (Boxing.Box("x"), Boxing.Box("cde"));
        Report(0, 0, 2);

        foreach (bool byGroups in new[] { false, true })
        {
            size = 0;
            Report(0, 0, 0);
            var late = new CollectionViewSource { IsSourceGrouped = byGroups };
            IntPtr source = Ccw.Get(Shim.For(late), Iids.UI_Xaml_Data_ICollectionViewSource);
            hr = UI_Xaml_Data_ICollectionViewSource_Call.put_Source(source, vector);
            Ccw.ComRelease(source);
            var waiting = new Microsoft.UI.Xaml.Controls.ListView();
            waiting.ItemsSource = late.View;
            items[0] = Boxing.Box("ab");
            hr |= Report(1, 0, 1);
            items[1] = Boxing.Box("cd");
            hr |= Report(1, 1, 2);
            check(hr == 0 && waiting.Items.Count > 1 && waiting.SelectedIndex == -1, $"a list that starts empty selects nothing later{(byGroups ? ", by groups" : "")}: {waiting.SelectedIndex} of {waiting.Items.Count}");
        }
        /* the items of a group replaced as a whole */
        (items[0], items[1], size) = (Boxing.Box("one"), Boxing.Box("two"), 2);
        var only = NativeList.From(vector)!;
        var whole = new CollectionViewSource { IsSourceGrouped = true, Source = new List<object> { only } }.View;
        CollectionViews.Track(whole);
        var rows = new Microsoft.UI.Xaml.Controls.ListView();
        rows.ItemsSource = whole;
        var results = new List<int>();
        void Replaced(string a, string b, bool keep)
        {
            rows.SelectedIndex = 1;
            items[0] = Boxing.Box(a);
            if (!keep) items[1] = Boxing.Box(b);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)(*(IntPtr**)handler)[3])(handler, vector, args);
            results.Add(rows.SelectedIndex);
        }
        (change, index) = (0, 0);
        Replaced("other", "", true);
        Replaced("other", "two", false);
        Replaced("other", "three", false);
        Replaced("three", "three", false);
        results.Add(whole.CurrentPosition);
        check(results.SequenceEqual([1, 0, -1, 1, 0]), $"a replaced group keeps the selected item if it is the same object, has the first instead of an equal one, and none without: {string.Join(", ", results)}");

        (items[0], items[1], size) = (Boxing.Box("one"), Boxing.Box("two"), 2);
        var again = new Microsoft.UI.Xaml.Controls.ListView();
        again.ItemsSource = NativeList.From(vector);
        again.SelectedIndex = 1;
        var given = again.ItemsSource;
        again.ItemsSource = NativeList.From(vector);
        check(ReferenceEquals(again.ItemsSource, given) && again.SelectedIndex == 1, $"a list that gets the source it has keeps its selected item: {again.SelectedIndex}");

        var sources = new Sources { Items = NativeList.From(vector) };
        var bound = new Microsoft.UI.Xaml.Controls.ListView();
        bound.SetBinding(Microsoft.UI.Xaml.Controls.ItemsControl.ItemsSourceProperty, new Binding { Source = sources, Path = new Microsoft.UI.Xaml.PropertyPath("Items") });
        bound.SelectedIndex = 1;
        given = bound.ItemsSource;
        sources.Items = NativeList.From(vector);
        check(given is NativeList && ReferenceEquals(bound.ItemsSource, given) && bound.SelectedIndex == 1, $"also when a binding gives it: {bound.SelectedIndex}");
        var empty = new CollectionViewSource { IsSourceGrouped = true, Source = new List<object>() }.View;
        sources.Items = empty;
        check(ReferenceEquals(bound.ItemsSource, empty) && empty.CurrentPosition == -1, $"a binding to a view without items: {empty.CurrentPosition}");
        sources.Items = null;
        check(bound.ItemsSource == null && bound.Items.Count == 0, "and then to nothing");
        GC.KeepAlive(list);
        Ccw.ComRelease(handler);
    }

    sealed class Sources : System.ComponentModel.INotifyPropertyChanged
    {
        object? items;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public object? Items { get => items; set { items = value; PropertyChanged?.Invoke(this, new(nameof(Items))); } }
    }
}
