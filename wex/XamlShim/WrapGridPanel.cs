// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Arrow-key rules ported from microsoft-ui-xaml (dxaml/xcp/components/moco/lib/WrappingLayoutStrategyImpl.cpp):
// Copyright (c) Microsoft Corporation. Licensed under the MIT License.
//
// ItemsWrapGrid, which Uno has as an empty class: its items get no size and no place, and a GridView shows nothing
// (BXAML-23). This one lays them out as Windows does, without group headers:
//  - the layout is WrapGridLayout in the modified Uno.UI.dll (packaging/build-uno-ui.ps1, branch wex/uno-ui-7.0.65):
//    one cell for all items, items per line from the room across, rows for Orientation Horizontal (its header has
//    the rules). It is a VirtualizingPanelLayout (BXAML-29): only the lines in and near the viewport have containers,
//    and the focused container is kept while it is out of view, as WinUI does;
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

public sealed class WrapGridPanel : ItemsWrapGrid, IVirtualizingPanel
{
    readonly WrapGridLayout layout;

    public WrapGridPanel()
    {
        layout = new WrapGridLayout(this);
        layout.Initialize(this);
        foreach (var property in new[] { OrientationProperty, ItemWidthProperty, ItemHeightProperty, MaximumRowsOrColumnsProperty, GroupPaddingProperty })
            RegisterPropertyChangedCallback(property, (o, _) => ((WrapGridPanel)o).Relayout());
        KeyDown += OnKeyDown;
    }

    VirtualizingPanelLayout IVirtualizingPanel.GetLayouter() => layout;

    /* a new cell and new lines: the containers are made again */
    void Relayout()
    {
        layout.ForgetCell();
        settled = false;
        layout.Refresh();
        InvalidateMeasure();
    }

    /* the cell is taken from the first item, but a container's first measure may come before its template's content
       (a GridViewItem's minimum, 44x44): until a measure ran with all containers loaded, the cell is taken again in
       each measure, and a measure follows the first container's Loaded. Then it stays (as Windows' cell does), so
       containers made after a large scroll cannot change it and the lines under the offset */
    protected override Size MeasureOverride(Size availableSize)
    {
        if (!settled)
            layout.ForgetCell();
        var desired = layout.MeasureOverride(availableSize);
        Ccw.Trace($"wrap grid measure {availableSize}: desired {desired}, cell {layout.Cell}, {layout.PerLine} per line, {Children.Count} children, settled {settled}");
        if (!settled && Children.Count > 0)
        {
            if (Children.OfType<FrameworkElement>().FirstOrDefault(c => !c.IsLoaded) is not { } pending)
                settled = true;
            else if (!waiting)
            {
                waiting = true;
                void Loaded(object sender, RoutedEventArgs e)
                {
                    pending.Loaded -= Loaded;
                    waiting = false;
                    InvalidateMeasure();
                }
                pending.Loaded += Loaded;
            }
        }
        return desired;
    }
    bool settled, waiting;

    /* the lines from the start across, in all the room given, as Windows' panel: the layout's own size (the lines'
       breadth) would be centred in it */
    protected override Size ArrangeOverride(Size finalSize)
    {
        layout.ArrangeOverride(finalSize);
        return finalSize;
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
    public int Target(VirtualKey key, int index, int count) => Target(key, index, count, layout.PerLine, Rows);

    internal static int Target(VirtualKey key, int index, int count, int perLine, bool rows)
    {
        if (key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down) || index < 0 || index >= count) return -1;
        int step = key is VirtualKey.Left or VirtualKey.Up ? -1 : 1;
        bool alongLine = rows ? key is VirtualKey.Left or VirtualKey.Right : key is VirtualKey.Up or VirtualKey.Down;
        if (alongLine) return Math.Clamp(index + step, 0, count - 1);
        int next = index + step * perLine;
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

    /* rows: items stacked left to right, the lines below each other; along: the direction the lines follow each other */
    bool Rows => Orientation == Orientation.Horizontal;
    double Along(Size s) => Rows ? s.Height : s.Width;

    /* Uno's are stubs that throw; with one cell, the items in the scroll viewer's viewport follow from its offset: an
       application reads them for its scroll position and to load more items */
    public new int FirstVisibleIndex => Visible().First;
    public new int LastVisibleIndex => Visible().Last;

    int Count => ItemsControl.GetItemsOwner(this)?.Items.Count ?? Children.Count;

    (int First, int Last) Visible()
    {
        if (Count == 0) return (-1, -1);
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
    internal (int First, int Last) VisibleRange(double start, double end) => VisibleRange(start, end, Count, layout.PerLine, Along(layout.Cell));

    internal static (int First, int Last) VisibleRange(double start, double end, int count, int lines, double size)
    {
        int used = (count + lines - 1) / lines;
        if (count == 0 || double.IsNaN(start) || double.IsNaN(end) || !(end > start) || !(size > 0)) return (-1, -1);
        double firstLine = Math.Clamp(Math.Floor(start / size), 0, used), lastLine = Math.Clamp(Math.Ceiling(end / size) - 1, -1, used - 1);
        if (firstLine > lastLine) return (-1, -1);
        return ((int)firstLine * lines, Math.Min(count - 1, ((int)lastLine + 1) * lines - 1));
    }
}
