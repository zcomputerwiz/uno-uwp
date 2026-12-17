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
        GC.KeepAlive(list);
        Ccw.ComRelease(handler);
    }
}
