// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// UIElement.ActualSize and ActualOffset (IUIElement10): the layout results of the Uno element.
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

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
