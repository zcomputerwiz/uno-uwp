// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* AcrylicBrush made by an application in code. The brush is Uno's. Uno has TintTransitionDuration only as a property that
 * does nothing, with a default of 0: the value is kept there, so that the property object and the getter agree, and one
 * that was never set reads as 500 ms (not measured on Windows). A change of the tint shows at once. */
using UnoAcrylic = Microsoft.UI.Xaml.Media.AcrylicBrush;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Media_AcrylicBrush
{
    int IUI_Xaml_Media_IAcrylicBrush_Abi.get_TintTransitionDuration(long* result)
    {
        var set = ((UnoAcrylic)UnoObject!).ReadLocalValue(UnoAcrylic.TintTransitionDurationProperty);
        *result = set is TimeSpan t ? t.Ticks : TimeSpan.FromMilliseconds(500).Ticks;
        return 0;
    }

    int IUI_Xaml_Media_IAcrylicBrush_Abi.put_TintTransitionDuration(long value)
    {
        ((UnoAcrylic)UnoObject!).SetValue(UnoAcrylic.TintTransitionDurationProperty, TimeSpan.FromTicks(value));
        return 0;
    }
}
