// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// PointerRoutedEventArgs.GetCurrentPoint(relativeTo) and GetIntermediatePoints: instance methods (the generated
// default reads them as attached properties of a statics interface). Their PointerPoint is Uno's
// Microsoft.UI.Input.PointerPoint, handed out as Windows.UI.Input.PointerPoint (Shim.FindShimType).
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public partial class UI_Xaml_Input_PointerRoutedEventArgs
{
    public unsafe int GetCurrentPoint(IntPtr relativeTo, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (UnoObject is not Mux.Input.PointerRoutedEventArgs args) return unchecked((int)0x80004003);   /* E_POINTER */
        var element = relativeTo == IntPtr.Zero ? null : Boxing.Unbox(relativeTo) as Mux.UIElement;
        *result = Boxing.BoxAs(args.GetCurrentPoint(element), Iids.UI_Input_IPointerPoint);
        return 0;
    }

    public unsafe int GetIntermediatePoints(IntPtr relativeTo, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (UnoObject is not Mux.Input.PointerRoutedEventArgs args) return unchecked((int)0x80004003);
        var element = relativeTo == IntPtr.Zero ? null : Boxing.Unbox(relativeTo) as Mux.UIElement;
        *result = Boxing.Box(args.GetIntermediatePoints(element).Cast<object>().ToList());
        return 0;
    }
}
