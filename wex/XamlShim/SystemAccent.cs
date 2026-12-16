// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The user's accent colour. Windows gives an application SystemAccentColor and its six shades from the palette the
// colour settings store (HKCU\...\Explorer\Accent, AccentPalette), which Windows.UI.ViewManagement.UISettings reads in
// Wine too; Uno has fixed colours. The dictionary made here is merged into the application's resources after the system
// styles and before the application's own, so an application can still set its own accent.
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

static class SystemAccent
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";

    /* in the palette's order; each entry is R, G, B and an unused byte */
    public static readonly string[] Names = ["SystemAccentColorLight3", "SystemAccentColorLight2", "SystemAccentColorLight1",
        "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"];

    /* without a palette: Windows' default blue, the values Wine's UISettings uses */
    static readonly byte[] standard = [0xa6, 0xd8, 0xff, 0, 0x76, 0xb9, 0xed, 0, 0x42, 0x9c, 0xe3, 0, 0x00, 0x78, 0xd7, 0,
        0x00, 0x5a, 0x9e, 0, 0x00, 0x42, 0x75, 0, 0x00, 0x26, 0x42, 0];

    static byte[] Palette()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
            if (key?.GetValue("AccentPalette") is byte[] stored && stored.Length >= standard.Length) return stored;
        }
        catch (Exception e) { Ccw.Log($"accent palette: {e.Message}"); }
        return standard;
    }

    public static Mux.ResourceDictionary Resources() => Resources(Palette());

    public static Mux.ResourceDictionary Resources(byte[] palette)
    {
        var d = new Mux.ResourceDictionary();
        for (var i = 0; i < Names.Length; i++)
            d[Names[i]] = Windows.UI.Color.FromArgb(255, palette[i * 4], palette[i * 4 + 1], palette[i * 4 + 2]);
        return d;
    }
}
