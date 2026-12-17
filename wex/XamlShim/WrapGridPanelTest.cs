// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Self-test of WrapGridPanel: the cell, the items per line and the places, as WinUI's wrapping layout gives them.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace XamlShim.Abi;

static class WrapGridPanelTest
{
    static WrapGridPanel Panel(int count, Action<WrapGridPanel>? set = null)
    {
        var panel = new WrapGridPanel { Orientation = Orientation.Horizontal };
        set?.Invoke(panel);
        for (int i = 0; i < count; i++)
            panel.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Width = i == 0 ? 100 : 60, Height = i == 0 ? 50 : 30 });
        return panel;
    }

    static string Layout(WrapGridPanel panel, Size available)
    {
        panel.Measure(available);
        var desired = panel.DesiredSize;
        panel.Arrange(new Rect(0, 0, desired.Width, desired.Height));
        /* the slot each item was given (the items themselves are smaller and centred in it) */
        var slots = panel.Children.OfType<FrameworkElement>().Select(Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot).ToArray();
        var places = slots.Select(r => $"{r.X:0},{r.Y:0}").ToArray();
        var cell = slots.Length > 0 ? $"{slots[^1].Width:0}x{slots[^1].Height:0}" : "none";
        return $"{desired.Width:0}x{desired.Height:0}: " + string.Join(" ", places) + "; cell " + cell;
    }

    public static void Run(Action<bool, string> check)
    {
        void Is(string got, string expected, string how) => check(got == expected, $"wrap grid, {how}: {got}");

        Is(Layout(Panel(5), new(350, double.PositiveInfinity)), "300x100: 0,0 100,0 200,0 0,50 100,50; cell 100x50",
           "rows of three in 350, the cell from the first item");
        Is(Layout(Panel(2), new(350, double.PositiveInfinity)), "200x50: 0,0 100,0; cell 100x50", "fewer items than fit in a row");
        Is(Layout(Panel(5, p => p.MaximumRowsOrColumns = 2), new(350, double.PositiveInfinity)), "200x150: 0,0 100,0 0,50 100,50 0,100; cell 100x50",
           "at most two in a row");
        Is(Layout(Panel(3, p => { p.ItemWidth = 120; p.ItemHeight = 40; }), new(250, double.PositiveInfinity)), "240x80: 0,0 120,0 0,40; cell 120x40",
           "ItemWidth and ItemHeight");
        Is(Layout(Panel(3), new(50, double.PositiveInfinity)), "50x150: 0,0 0,50 0,100; cell 50x50", "less room than one item: one in a row, the first item and so the cell held to the room");
        Is(Layout(Panel(5, p => p.Orientation = Orientation.Vertical), new(double.PositiveInfinity, 120)), "300x100: 0,0 0,50 100,0 100,50 200,0; cell 100x50",
           "vertical: columns of two in 120");
        Is(Layout(Panel(4, p => p.GroupPadding = new Thickness(10, 5, 10, 5)), new(330, double.PositiveInfinity)), "320x110: 10,5 110,5 210,5 10,55; cell 100x50",
           "GroupPadding around the lines");
        Is(Layout(Panel(0), new(330, double.PositiveInfinity)).Split(';')[0], "0x0: ", "no items");

        /* arrow keys, in rows of three of seven items, and in columns of three */
        var keys = Panel(7);
        Layout(keys, new(350, double.PositiveInfinity));
        string Moves(WrapGridPanel p) => string.Join(" ", new[] { (Windows.System.VirtualKey.Right, 2), (Windows.System.VirtualKey.Right, 6), (Windows.System.VirtualKey.Left, 0),
            (Windows.System.VirtualKey.Down, 1), (Windows.System.VirtualKey.Down, 4), (Windows.System.VirtualKey.Down, 5), (Windows.System.VirtualKey.Up, 1),
            (Windows.System.VirtualKey.Up, 4) }.Select(m => p.Target(m.Item1, m.Item2, 7)));
        Is(Moves(keys), "3 6 0 4 4 5 1 1", "keys in rows: along a line by one, across by a line, none past the ends");
        var columns = Panel(7, p => p.Orientation = Orientation.Vertical);
        Layout(columns, new(double.PositiveInfinity, 160));
        Is(Moves(columns), "5 6 0 2 5 6 0 3", "keys in columns: right and left a column, down and up by one");

        /* the members of Uno's the arrow keys use, so that an update of Uno breaks this test and not the keys */
        check(WrapGridPanel.Missing.Length == 0, $"wrap grid, Uno's FocusedIndexContainerItem (int, SelectorItem, object), TryMoveKeyboardFocusAndSelection and KeyboardModifiers: " +
              (WrapGridPanel.Missing.Length == 0 ? "found" : "missing " + WrapGridPanel.Missing));

        /* the visible items: seven in rows of three (cell 100x50), seen between two offsets along the lines */
        string Seen(double start, double end) => keys.VisibleRange(start, end) is var (f, l) ? $"{f}-{l}" : "";
        Is(string.Join(" ", Seen(0, 80), Seen(60, 110), Seen(50, 100), Seen(500, 600), Seen(0, double.PositiveInfinity), Seen(40, 40), Seen(double.NaN, 10)),
           "0-5 3-6 3-5 -1--1 0-6 -1--1 -1--1", "visible items: lines partly seen count, an edge does not, none past the end");
        Is($"{keys.FirstVisibleIndex} {keys.LastVisibleIndex} {Reflect.Get(Shim.For(keys), "LastVisibleIndex")} {Panel(0).FirstVisibleIndex}", "0 6 6 -1",
           "FirstVisibleIndex and LastVisibleIndex without a scroll viewer: all, also as an application reads them; none without items");

        /* what an application gets: a panel made in code is this one, and is an ItemsWrapGrid to it; a tile is a GridViewItem */
        var made = ShimFactory.CreateUno("Windows.UI.Xaml.Controls.ItemsWrapGrid");
        check(made is WrapGridPanel && Shim.For(made) is UI_Xaml_Controls_ItemsWrapGrid,
              $"wrap grid, an ItemsWrapGrid made in code: {made?.GetType().Name}, {(made == null ? "" : Shim.For(made).GetType().Name)}");
        var tile = Shim.For(new GridViewItem());
        check(tile is UI_Xaml_Controls_GridViewItem, $"wrap grid, a tile is handed out as a GridViewItem: {tile.GetType().Name}");
    }
}
