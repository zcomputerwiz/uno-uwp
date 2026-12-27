// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// ItemsSource of a collection that is no vector: a read-only list or a query of C#'s (IReadOnlyList, IEnumerable), which can only be gone through
// (IBindableIterable). Its items are read once, when it is given, as Windows does, and the application gets its own object back.
using System.Runtime.InteropServices;
using MuxControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

public sealed unsafe class EnumeratedItems : List<object?>
{
    static readonly Guid IID_IBindableIterable = new("036d2c08-df29-41af-8aa2-d774be62ba6f");
    readonly IntPtr origin;

    EnumeratedItems(IntPtr given) { origin = given; Ccw.ComAddRef(given); }
    ~EnumeratedItems() => Ccw.ComRelease(origin);

    /* the value of an ItemsSource property for what an application gives */
    internal static object? Of(IntPtr value)
    {
        var known = Boxing.UnboxObject(value);
        if (known is not NativeObject || Ccw.QueryInterface(value, IID_IBindableIterable, out var iterable) < 0) return known;
        var items = new EnumeratedItems(value);
        IntPtr iterator = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)iterable)[6])(iterable, &iterator));
            var v = *(IntPtr**)iterator;
            byte more;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)v[7])(iterator, &more));
            while (more != 0)
            {
                IntPtr item;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)v[6])(iterator, &item));
                items.Add(Boxing.UnboxObject(item));
                if (item != IntPtr.Zero) Ccw.ComRelease(item);
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)v[8])(iterator, &more));
            }
            if (Ccw.Calls) Ccw.Log($"items gone through: {items.Count}");
            return items;
        }
        finally
        {
            if (iterator != IntPtr.Zero) Ccw.ComRelease(iterator);
            Ccw.ComRelease(iterable);
        }
    }

    internal static int Give(object? value, IntPtr* result)
    {
        if (value is EnumeratedItems { origin: var given })
        {
            Ccw.ComAddRef(given);
            *result = given;
        }
        else *result = Boxing.BoxObject(value);
        return 0;
    }
}

public unsafe partial class Microsoft_UI_Xaml_Controls_ItemsRepeater
{
    MuxControls.ItemsRepeater Repeater => (MuxControls.ItemsRepeater)UnoObject!;
    int IMicrosoft_UI_Xaml_Controls_IItemsRepeater_Abi.get_ItemsSource(IntPtr* result) => EnumeratedItems.Give(Repeater.ItemsSource, result);
    int IMicrosoft_UI_Xaml_Controls_IItemsRepeater_Abi.put_ItemsSource(IntPtr value) { Repeater.ItemsSource = EnumeratedItems.Of(value); return 0; }
}

public unsafe partial class UI_Xaml_Controls_ItemsControl
{
    int IUI_Xaml_Controls_IItemsControl_Abi.get_ItemsSource(IntPtr* result) => EnumeratedItems.Give(((MuxControls.ItemsControl)UnoObject!).ItemsSource, result);
    int IUI_Xaml_Controls_IItemsControl_Abi.put_ItemsSource(IntPtr value) { ((MuxControls.ItemsControl)UnoObject!).ItemsSource = EnumeratedItems.Of(value); return 0; }
}
