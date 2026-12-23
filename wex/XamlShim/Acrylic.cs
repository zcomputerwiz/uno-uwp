// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* AcrylicBrush made by an application in code. The brush is Uno's; only TintTransitionDuration is not there: the value is
 * kept (Windows' default is 500 ms) and a change of the tint shows at once. */
namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Media_AcrylicBrush
{
    long tintTransition = TimeSpan.FromMilliseconds(500).Ticks;

    int IUI_Xaml_Media_IAcrylicBrush_Abi.get_TintTransitionDuration(long* result) { *result = tintTransition; return 0; }
    int IUI_Xaml_Media_IAcrylicBrush_Abi.put_TintTransitionDuration(long value) { tintTransition = value; return 0; }
}
