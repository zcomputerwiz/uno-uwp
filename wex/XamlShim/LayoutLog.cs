// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Layout values an application reads to size its content, logged with XAMLSHIM_CALLS=1 (the generated getters log
// only the call): the scroll viewer's viewport and zoom, and the XAML root's rasterization scale.

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Controls_ScrollViewer
{
    Microsoft.UI.Xaml.Controls.ScrollViewer Sv => (Microsoft.UI.Xaml.Controls.ScrollViewer)UnoObject!;

    int IUI_Xaml_Controls_IScrollViewer_Abi.get_ViewportWidth(double* result)
    {
        *result = Sv.ViewportWidth;
        if (Ccw.Calls) Ccw.Log($"get_ViewportWidth ScrollViewer {Sv.Name} = {*result} (actual {Sv.ActualWidth})");
        return 0;
    }

    int IUI_Xaml_Controls_IScrollViewer_Abi.get_ZoomFactor(float* result)
    {
        *result = Sv.ZoomFactor;
        if (Ccw.Calls) Ccw.Log($"get_ZoomFactor ScrollViewer {Sv.Name} = {*result}");
        return 0;
    }
}

public unsafe partial class UI_Xaml_XamlRoot
{
    int IUI_Xaml_IXamlRoot_Abi.get_RasterizationScale(double* result)
    {
        var root = (Microsoft.UI.Xaml.XamlRoot)UnoObject!;
        *result = root.RasterizationScale;
        if (Ccw.Calls) Ccw.Log($"get_RasterizationScale = {*result} (size {root.Size})");
        return 0;
    }
}
