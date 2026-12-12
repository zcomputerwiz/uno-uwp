// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Composition members over Uno's compositor that the generator does not map: Windows.Foundation.TimeSpan
// values (100-nanosecond ticks).

using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

public unsafe partial class UI_Composition_KeyFrameAnimation
{
    Muc.KeyFrameAnimation Animation => (Muc.KeyFrameAnimation)UnoObject!;

    public int get_Duration(long* result) { *result = Animation.Duration.Ticks; return 0; }
    public int put_Duration(long value) { Animation.Duration = TimeSpan.FromTicks(value); return 0; }
    public int get_DelayTime(long* result) { *result = Animation.DelayTime.Ticks; return 0; }
    public int put_DelayTime(long value) { Animation.DelayTime = TimeSpan.FromTicks(value); return 0; }
}
