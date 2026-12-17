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
    readonly Style style;

    RowStyles(Type type, Style style) { this.type = type; this.style = style; }

    public ResourceDictionary GetResourceDictionary() => new() { [type] = style };

    /* after Uno has registered its own, before any row is made and before the application's resources are there: a style of
     * the application with the same key is never a default style */
    public static void Register(ResourceDictionary system)
    {
        foreach (var type in new[] { typeof(ListViewItem), typeof(GridViewItem) })
            Style.RegisterDefaultStyleForType(type, new RowStyles(type, (Style)system[type]));
    }
}

/* The rows of a list that neither selects nor takes clicks do not react to the pointer. Uno has the rule in a method that
 * never runs, so its rows light up; ListViewItemPresenter, which has no such states in Uno, never showed it. */
public sealed partial class RowStates : VisualStateManager
{
    protected override bool GoToStateCore(Control control, FrameworkElement templateRoot, string stateName, VisualStateGroup group, VisualState state, bool useTransitions)
    {
        if (group?.Name == "CommonStates" && ItemsControl.ItemsControlFromItemContainer(control) is ListViewBase { SelectionMode: ListViewSelectionMode.None, IsItemClickEnabled: false } &&
            group.States.FirstOrDefault(s => s.Name == "Normal") is { } normal)
            return base.GoToStateCore(control, templateRoot, "Normal", group, normal, useTransitions);
        return base.GoToStateCore(control, templateRoot, stateName, group, state, useTransitions);
    }
}
