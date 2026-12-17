// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Layout rules ported from microsoft-ui-xaml (dxaml/xcp/components/moco/lib/WrappingLayoutStrategyImpl.cpp):
// Copyright (c) Microsoft Corporation. Licensed under the MIT License.
//
// ItemsWrapGrid, which Uno has as an empty class: its items get no size and no place, and a GridView shows nothing
// (BXAML-23). This one lays them out as Windows does, without virtualization and without group headers:
//  - every item has the same cell: ItemWidth and ItemHeight where set, the rest from the first item, measured with the
//    room across the lines (less GroupPadding) and no limit along them;
//  - Orientation is the direction items are stacked in a line: Horizontal fills a row, then the next row below;
//  - items per line: the room across divided by the cell, at least 1, at most MaximumRowsOrColumns when that is set;
//  - the desired size is that of the lines used, with GroupPadding around them;
//  - arrow keys (GetTargetIndexFromNavigationAction): along a line the next or previous item, held at the first and
//    the last; across the lines the item a line further, or none at the first and the last line. Uno moves the focus
//    and the selection (ListViewBase.TryMoveKeyboardFocusAndSelection); left to it, it would take this panel's lines
//    for a vertical list, as it cannot ask it its direction;
//  - FirstVisibleIndex and LastVisibleIndex from the scroll viewer's offset and viewport (Uno's throw).
// The theme's GridView, an application's XAML and an application's code all get this class instead of Uno's.
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;

namespace XamlShim.Abi;

public sealed class WrapGridPanel : ItemsWrapGrid
{
    Size cell = new(1, 1);
    int lines = 1;

    public WrapGridPanel()
    {
        foreach (var property in new[] { OrientationProperty, ItemWidthProperty, ItemHeightProperty, MaximumRowsOrColumnsProperty, GroupPaddingProperty })
            RegisterPropertyChangedCallback(property, (o, _) => ((UIElement)o).InvalidateMeasure());
        KeyDown += OnKeyDown;
    }

    /* Uno's internal members the arrow keys need; Missing names those not found as expected (a self-test checks it) */
    static readonly PropertyInfo? focused = typeof(ListViewBase).GetProperty("FocusedIndexContainerItem", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly MethodInfo? move = typeof(ListViewBase).GetMethod("TryMoveKeyboardFocusAndSelection", BindingFlags.Instance | BindingFlags.NonPublic,
                                                                       [typeof(int), typeof(VirtualKeyModifiers)]);

    static readonly PropertyInfo? modifiers = typeof(KeyRoutedEventArgs).GetProperty("KeyboardModifiers", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    internal static readonly string Missing = string.Join(", ", new[]
    {
        focused == null ? "ListViewBase.FocusedIndexContainerItem" :
            focused.PropertyType != typeof(ValueTuple<int, SelectorItem, object>) ? $"ListViewBase.FocusedIndexContainerItem as (int, SelectorItem, object), not {focused.PropertyType}" : null,
        move == null ? "ListViewBase.TryMoveKeyboardFocusAndSelection(int, VirtualKeyModifiers)" : null,
        modifiers == null || modifiers.PropertyType != typeof(VirtualKeyModifiers) ? "KeyRoutedEventArgs.KeyboardModifiers" : null,
    }.Where(m => m != null));
    static bool told;

    /* the index an arrow key leads to from index, or -1 */
    public int Target(VirtualKey key, int index, int count)
    {
        if (key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down) || index < 0 || index >= count) return -1;
        int step = key is VirtualKey.Left or VirtualKey.Up ? -1 : 1;
        bool alongLine = Rows ? key is VirtualKey.Left or VirtualKey.Right : key is VirtualKey.Up or VirtualKey.Down;
        if (alongLine) return Math.Clamp(index + step, 0, count - 1);
        int next = index + step * lines;
        return next >= 0 && next < count ? next : index;
    }

    void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Missing.Length > 0 && !told)
        {
            told = true;
            Ccw.Log($"a GridView's arrow keys are Uno's own (a vertical list), or lose Shift and Ctrl: Uno has no {Missing}");
        }
        if (e.Handled || focused == null || move == null || ItemsControl.GetItemsOwner(this) is not ListViewBase owner || !owner.IsEnabled) return;
        DependencyObject? at = e.OriginalSource as DependencyObject;
        while (at != null && at is not SelectorItem) at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at);
        if (at is not SelectorItem row || !ReferenceEquals(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(row), this)) return;
        int index = owner.IndexFromContainer(row), target = Target(e.Key, index, owner.Items.Count);
        if (target < 0) return;
        e.Handled = true;
        if (target == index) return;
        if (focused.GetValue(owner) is ValueTuple<int, SelectorItem, object> was && was.Item1 != index)
            focused.SetValue(owner, (index, row, owner.ItemFromContainer(row)));
        move.Invoke(owner, [target - index, modifiers?.GetValue(e) is VirtualKeyModifiers m ? m : VirtualKeyModifiers.None]);
    }

    static bool IsSet(double value) => !double.IsNaN(value) && value > 0;

    /* across: the direction items are stacked in a line; along: the direction the lines follow each other */
    bool Rows => Orientation == Orientation.Horizontal;
    double Across(Size s) => Rows ? s.Width : s.Height;
    double Along(Size s) => Rows ? s.Height : s.Width;
    Size Make(double across, double along) => Rows ? new(across, along) : new(along, across);
    (double Start, double End) PaddingAcross => Rows ? (GroupPadding.Left, GroupPadding.Right) : (GroupPadding.Top, GroupPadding.Bottom);
    (double Start, double End) PaddingAlong => Rows ? (GroupPadding.Top, GroupPadding.Bottom) : (GroupPadding.Left, GroupPadding.Right);

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = Children;
        var (acrossStart, acrossEnd) = PaddingAcross;
        var (alongStart, alongEnd) = PaddingAlong;
        double room = Math.Max(0, Across(availableSize) - acrossStart - acrossEnd);
        if (children.Count == 0)
        {
            lines = 1;
            return new(0, 0);
        }

        double width = ItemWidth, height = ItemHeight;
        var first = Make(room, double.PositiveInfinity);
        if (IsSet(width)) first.Width = width;
        if (IsSet(height)) first.Height = height;
        children[0].Measure(first);
        var desired = children[0].DesiredSize;
        cell = new(IsSet(width) ? width : Math.Max(1, desired.Width), IsSet(height) ? height : Math.Max(1, desired.Height));
        for (int i = 1; i < children.Count; i++) children[i].Measure(cell);

        /* in floating point, as the room may be infinite; then cut to a whole number */
        double fit = Math.Max(1.0, room / Across(cell));
        if (!(fit >= 1)) fit = 1;
        if (MaximumRowsOrColumns > 0) fit = Math.Min(fit, MaximumRowsOrColumns);
        lines = (int)Math.Min(50000.0, fit);

        int count = children.Count, along = (count + lines - 1) / lines;
        return Make(acrossStart + Math.Min(lines, count) * Across(cell) + acrossEnd, alongStart + along * Along(cell) + alongEnd);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (acrossStart, _) = PaddingAcross;
        var (alongStart, _) = PaddingAlong;
        var children = Children;
        for (int i = 0; i < children.Count; i++)
        {
            var at = Make(acrossStart + i % lines * Across(cell), alongStart + i / lines * Along(cell));
            children[i].Arrange(new Rect(at.Width, at.Height, cell.Width, cell.Height));
        }
        return finalSize;
    }

    /* Uno's are stubs that throw; with every item made and one cell, the items in the scroll viewer's viewport follow from
       its offset: an application reads them for its scroll position and to load more items */
    public new int FirstVisibleIndex => Visible().First;
    public new int LastVisibleIndex => Visible().Last;

    (int First, int Last) Visible()
    {
        if (Children.Count == 0) return (-1, -1);
        DependencyObject? up = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(this);
        while (up != null && up is not ScrollViewer) up = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(up);
        if (up is ScrollViewer scroller)
        {
            try
            {
                var at = TransformToVisual(scroller).TransformPoint(new Point(0, 0));
                double offset = -(Rows ? at.Y : at.X);
                return VisibleRange(offset, offset + (Rows ? scroller.ViewportHeight : scroller.ViewportWidth));
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
        }
        return VisibleRange(0, Along(RenderSize));
    }

    /* the first and the last item at least partly between start and end along the lines, in the panel's coordinates */
    internal (int First, int Last) VisibleRange(double start, double end)
    {
        int count = Children.Count, used = (count + lines - 1) / lines;
        if (count == 0 || double.IsNaN(start) || double.IsNaN(end) || !(end > start)) return (-1, -1);
        var (alongStart, _) = PaddingAlong;
        double size = Along(cell);
        double firstLine = Math.Clamp(Math.Floor((start - alongStart) / size), 0, used), lastLine = Math.Clamp(Math.Ceiling((end - alongStart) / size) - 1, -1, used - 1);
        if (firstLine > lastLine) return (-1, -1);
        return ((int)firstLine * lines, Math.Min(count - 1, ((int)lastLine + 1) * lines - 1));
    }
}
