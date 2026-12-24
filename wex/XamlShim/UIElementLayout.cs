// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// UIElement.ActualSize and ActualOffset (IUIElement10): the layout results of the Uno element.
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

/* LayoutInformation.GetLayoutExceptionElement, which the Store asks in its handler of unhandled exceptions: Uno does not know the element
 * a layout failed in, and Windows gives none either when no layout failed */
public unsafe partial class UI_Xaml_Controls_Primitives_LayoutInformation_Factory
{
    int IUI_Xaml_Controls_Primitives_ILayoutInformationStatics_Abi.GetLayoutExceptionElement(IntPtr dispatcher, IntPtr* result) { *result = IntPtr.Zero; return 0; }
}

public partial class UI_Xaml_UIElement
{
    public unsafe int get_ActualSize(System.Numerics.Vector2* result)
    {
        if (UnoObject is not Mux.UIElement element) return unchecked((int)0x80004003);   /* E_POINTER */
        *result = element.ActualSize;
        return 0;
    }

    public unsafe int get_ActualOffset(System.Numerics.Vector3* result)
    {
        if (UnoObject is not Mux.UIElement element) return unchecked((int)0x80004003);
        *result = element.ActualOffset;
        return 0;
    }
}
