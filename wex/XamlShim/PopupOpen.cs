// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* Popup.IsOpen. A popup made in code and put nowhere opens over the window on Windows (UWP has one window to a view); Uno
 * wants to be told the root, as WinUI does, and does not open it otherwise (BXAML-79). One in the tree has its root, and
 * one the application gave a root, itself or by its child, keeps it. One opened before the
 * window has content shows with it, as on Windows 10. Not covered: IsOpen set by SetValue or a {Binding} on such a popup. */
using UnoPopup = Microsoft.UI.Xaml.Controls.Primitives.Popup;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Controls_Primitives_Popup
{
    int IUI_Xaml_Controls_Primitives_IPopup_Abi.put_IsOpen(byte value)
    {
        var popup = (UnoPopup)UnoObject!;
        if (value != 0 && popup.XamlRoot == null && popup.Child?.XamlRoot == null
            && UI_Xaml_Window.RootOf(UI_Xaml_Window.Current) is { } root) popup.XamlRoot = root;
        popup.IsOpen = value != 0;
        return 0;
    }
}
