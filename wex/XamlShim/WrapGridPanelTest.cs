// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Self-test of WrapGridPanel's rules: the cell, the items per line, the places and the arrow keys, as WinUI's wrapping
// layout gives them. The panel lays out only inside a GridView, with Uno's virtualizing layout; the XAML probe's
// bigtiles sessions check that.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace XamlShim.Abi;

static class WrapGridPanelTest
{
    /* count items in cells of cell, room across and the padding: where each goes, line after line */
    static string Places(int count, double room, Size cell, int maximum = 0, bool rows = true, Thickness padding = default)
    {
        double across = rows ? cell.Width : cell.Height, along = rows ? cell.Height : cell.Width;
        double paddingAcross = rows ? padding.Left + padding.Right : padding.Top + padding.Bottom;
        int perLine = WrapGridLayout.Fit(room - paddingAcross, across, maximum);
        var places = Enumerable.Range(0, count).Select(i => WrapGridLayout.Place(i % perLine, cell, padding, i / perLine * along, rows)).Select(p => $"{p.X:0},{p.Y:0}");
        return $"{perLine} per line: " + string.Join(" ", places);
    }

    public static void Run(Action<bool, string> check)
    {
        void Is(string got, string expected, string how) => check(got == expected, $"wrap grid, {how}: {got}");
        Size cell = new(100, 50);

        Is(Places(5, 350, cell), "3 per line: 0,0 100,0 200,0 0,50 100,50", "rows of three in 350");
        Is(Places(5, 350, cell, maximum: 2), "2 per line: 0,0 100,0 0,50 100,50 0,100", "at most two in a row");
        Is(Places(3, 50, cell), "1 per line: 0,0 0,50 0,100", "less room than one item: one in a row");
        Is(Places(5, 120, cell, rows: false), "2 per line: 0,0 0,50 100,0 100,50 200,0", "vertical: columns of two in 120");
        Is(Places(4, 330, cell, padding: new Thickness(10, 5, 10, 5)), "3 per line: 10,0 110,0 210,0 10,50", "GroupPadding across the lines");
        Is(Places(2, double.PositiveInfinity, cell, maximum: 4), "4 per line: 0,0 100,0", "infinite room, at most four");
        var noSize = WrapGridLayout.CellFrom(new(0, 0), double.NaN, double.NaN);
        Is($"{WrapGridLayout.CellFrom(new(100, 50), double.NaN, double.NaN)} {WrapGridLayout.CellFrom(new(60, 30), 120, 40)} {WrapGridLayout.CellFrom(new(60, 30), double.NaN, 40)} {noSize}",
           "100,50 120,40 60,40 1,1", "the cell: the first item's size, ItemWidth and ItemHeight where set, at least 1x1");

        /* arrow keys, in rows of three of seven items, and in columns of three */
        string Moves(bool rows) => string.Join(" ", new[] { (Windows.System.VirtualKey.Right, 2), (Windows.System.VirtualKey.Right, 6), (Windows.System.VirtualKey.Left, 0),
            (Windows.System.VirtualKey.Down, 1), (Windows.System.VirtualKey.Down, 4), (Windows.System.VirtualKey.Down, 5), (Windows.System.VirtualKey.Up, 1),
            (Windows.System.VirtualKey.Up, 4) }.Select(m => WrapGridPanel.Target(m.Item1, m.Item2, 7, 3, rows)));
        Is(Moves(true), "3 6 0 4 4 5 1 1", "keys in rows: along a line by one, across by a line, none past the ends");
        Is(Moves(false), "5 6 0 2 5 6 0 3", "keys in columns: right and left a column, down and up by one");

        /* the members of Uno's the arrow keys use, so that an update of Uno breaks this test and not the keys */
        check(WrapGridPanel.Missing.Length == 0, $"wrap grid, Uno's FocusedIndexContainerItem (int, SelectorItem, object), TryMoveKeyboardFocusAndSelection and KeyboardModifiers: " +
              (WrapGridPanel.Missing.Length == 0 ? "found" : "missing " + WrapGridPanel.Missing));

        /* the visible items: seven in rows of three (cell 100x50), seen between two offsets along the lines */
        string Seen(double start, double end) => WrapGridPanel.VisibleRange(start, end, 7, 3, 50) is var (f, l) ? $"{f}-{l}" : "";
        Is(string.Join(" ", Seen(0, 80), Seen(60, 110), Seen(50, 100), Seen(500, 600), Seen(0, double.PositiveInfinity), Seen(40, 40), Seen(double.NaN, 10)),
           "0-5 3-6 3-5 -1--1 0-6 -1--1 -1--1", "visible items: lines partly seen count, an edge does not, none past the end");
        var empty = new WrapGridPanel();
        Is($"{empty.FirstVisibleIndex} {empty.LastVisibleIndex} {Reflect.Get(Shim.For(empty), "LastVisibleIndex")}", "-1 -1 -1",
           "FirstVisibleIndex and LastVisibleIndex without items, also as an application reads them");

        /* what an application gets: a panel made in code is this one, and is an ItemsWrapGrid to it; a tile is a GridViewItem */
        var made = ShimFactory.CreateUno("Windows.UI.Xaml.Controls.ItemsWrapGrid");
        check(made is WrapGridPanel && Shim.For(made) is UI_Xaml_Controls_ItemsWrapGrid,
              $"wrap grid, an ItemsWrapGrid made in code: {made?.GetType().Name}, {(made == null ? "" : Shim.For(made).GetType().Name)}");
        var tile = Shim.For(new GridViewItem());
        check(tile is UI_Xaml_Controls_GridViewItem, $"wrap grid, a tile is handed out as a GridViewItem: {tile.GetType().Name}");
    }
}
