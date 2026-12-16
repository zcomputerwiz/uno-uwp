// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// muxc:BackdropMaterial.ApplyToRootOrPageBackground="True" on a page's root (the Calculator). There is no Mica here, so the
// page gets the solid colour WinUI's BackdropMaterial falls back to without it, following the page's theme. Uno's own
// property is not used: it takes Mica for active and makes the page transparent, which shows black.
using Mux = Microsoft.UI.Xaml;
using UnoControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

static class MicaFallback
{
    public const string Attribute = "BackdropMaterial.ApplyToRootOrPageBackground";

    /* WinUI's MicaController.DarkThemeColor and LightThemeColor (microsoft-ui-xaml, MIT) */
    static Windows.UI.Color ColorOf(Mux.ElementTheme theme) => theme == Mux.ElementTheme.Dark
        ? Windows.UI.Color.FromArgb(255, 32, 32, 32) : Windows.UI.Color.FromArgb(255, 243, 243, 243);

    public static void Apply(object? target)
    {
        if (target is not UnoControls.Control control) { Ccw.Log($"{Attribute} on {target?.GetType().Name}: left out"); return; }
        void Update() => control.Background = new Mux.Media.SolidColorBrush(ColorOf(control.ActualTheme));
        control.ActualThemeChanged += (_, _) => Update();
        /* the theme a page inherits is known once it is in the tree */
        control.Loaded += (_, _) => Update();
        Update();
    }
}
