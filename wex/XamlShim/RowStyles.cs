// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The default styles of the rows of a ListView and a GridView. Uno's draw a row with ListViewItemPresenter, whose class in
// Uno only shows the content: no padding, no colours, and nothing between and beside the content that takes a click, so a
// click there selects nothing. Uno also has the same rows made of ordinary elements, as Windows has (ListViewItemExpanded,
// GridViewItemExpanded); its WinUI 2 styles use that one for ListViewItem.
// Themes/UwpGeneric.xaml gives them to rows without a style of the application's own; these here are for rows whose style
// sets only some properties: the rest, the template included, comes from the default style.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

sealed class RowStyles : Uno.UI.IXamlResourceDictionaryProvider
{
    readonly Type type;
    readonly string key;

    RowStyles(Type type, string key) { this.type = type; this.key = key; }

    /* asked for once, when the first row is made */
    public ResourceDictionary GetResourceDictionary() => new() { [type] = Uno.UI.ResourceResolver.ResolveResourceStatic<Style>(key) };

    /* after Uno has registered its own and before any row is made */
    public static void Register()
    {
        Style.RegisterDefaultStyleForType(typeof(ListViewItem), new RowStyles(typeof(ListViewItem), "ListViewItemExpanded"));
        Style.RegisterDefaultStyleForType(typeof(GridViewItem), new RowStyles(typeof(GridViewItem), "GridViewItemExpanded"));
    }
}
