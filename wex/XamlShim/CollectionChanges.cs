// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Interop.NotifyCollectionChangedEventArgs: what a list of an application in .NET (ObservableCollection, by C#/WinRT) tells with its
// change. The runtime makes one for each change and gives it to every listener: to the shim (NativeLists.cs) and to a library of the package.

namespace XamlShim.Abi;

/* the values of one change; the lists are the application's (or null) and are held as long as this */
public sealed class OwnCollectionChange
{
    internal int Action, NewIndex, OldIndex;
    internal IntPtr NewItems, OldItems;

    internal OwnCollectionChange(int action, IntPtr newItems, IntPtr oldItems, int newIndex, int oldIndex)
    {
        (Action, NewItems, OldItems, NewIndex, OldIndex) = (action, newItems, oldItems, newIndex, oldIndex);
        if (newItems != IntPtr.Zero) Ccw.ComAddRef(newItems);
        if (oldItems != IntPtr.Zero) Ccw.ComAddRef(oldItems);
    }

    ~OwnCollectionChange()
    {
        if (NewItems != IntPtr.Zero) Ccw.ComRelease(NewItems);
        if (OldItems != IntPtr.Zero) Ccw.ComRelease(OldItems);
    }
}

/* The metadata has the action under .NET's name, which the generator does not know: pointer-sized in its declarations, 32 bits in fact. */
public unsafe partial class UI_Xaml_Interop_NotifyCollectionChangedEventArgs_Factory
{
    int IUI_Xaml_Interop_INotifyCollectionChangedEventArgsFactory_Abi.CreateInstanceWithAllParameters(IntPtr action, IntPtr newItems, IntPtr oldItems, int newIndex, int oldIndex,
                                                                                                     IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Shim.Compose(new UI_Xaml_Interop_NotifyCollectionChangedEventArgs { UnoObject = new OwnCollectionChange(unchecked((int)(long)action), newItems, oldItems, newIndex, oldIndex) }, outer, inner, result);
}

public unsafe partial class UI_Xaml_Interop_NotifyCollectionChangedEventArgs
{
    OwnCollectionChange Change => (OwnCollectionChange)UnoObject!;

    static int Give(IntPtr items, IntPtr* result)
    {
        if (items != IntPtr.Zero) Ccw.ComAddRef(items);
        *result = items;
        return 0;
    }

    int IUI_Xaml_Interop_INotifyCollectionChangedEventArgs_Abi.get_Action(IntPtr* result) { *(int*)result = Change.Action; return 0; }
    int IUI_Xaml_Interop_INotifyCollectionChangedEventArgs_Abi.get_NewItems(IntPtr* result) => Give(Change.NewItems, result);
    int IUI_Xaml_Interop_INotifyCollectionChangedEventArgs_Abi.get_OldItems(IntPtr* result) => Give(Change.OldItems, result);
    int IUI_Xaml_Interop_INotifyCollectionChangedEventArgs_Abi.get_NewStartingIndex(int* result) { *result = Change.NewIndex; return 0; }
    int IUI_Xaml_Interop_INotifyCollectionChangedEventArgs_Abi.get_OldStartingIndex(int* result) { *result = Change.OldIndex; return 0; }
}
