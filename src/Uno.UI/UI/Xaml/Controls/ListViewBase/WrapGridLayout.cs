// WINEEXPLORER CHANGE (wex/uno-ui-7.0.65, see WINEEXPLORER-CHANGES.md): new file.
// Copyright 2026 WineExplorer contributors. Licensed under the Apache License 2.0, as Uno Platform.
//
// Layout rules ported from microsoft-ui-xaml (dxaml/xcp/components/moco/lib/WrappingLayoutStrategyImpl.cpp):
// Copyright (c) Microsoft Corporation. Licensed under the MIT License.

#nullable enable

using System;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;

namespace Microsoft.UI.Xaml.Controls
{
	/// <summary>
	/// The lines of a virtualizing wrap grid, for <see cref="VirtualizingPanelLayout"/>: the layout of an
	/// <see cref="ItemsWrapGrid"/>'s properties, used by WineExplorer's XamlShim for its GridView panel.
	/// </summary>
	/// <remarks>
	/// - every item has the same cell: ItemWidth and ItemHeight where set, the rest from the first item made, measured
	///   with the room across the lines (less GroupPadding) and no limit along them;
	/// - Orientation is the direction items are stacked in a line: Horizontal fills a row, then the next row below, so
	///   the lines scroll vertically;
	/// - items per line: the room across divided by the cell, at least 1, at most MaximumRowsOrColumns when set;
	/// - a line holds the items of one row (or column), from a multiple of the items per line;
	/// - GroupPadding across the lines; not along them (the first line starts at 0, as in ItemsStackPanel).
	/// </remarks>
	internal sealed class WrapGridLayout : VirtualizingPanelLayout
	{
		private readonly ItemsWrapGrid _panel;
		private Size _cell;
		private bool _hasCell;

		public WrapGridLayout(ItemsWrapGrid panel)
		{
			_panel = panel;
		}

		internal int PerLine { get; private set; } = 1;

		internal Size Cell => _hasCell ? _cell : new Size(1, 1);

		/// <summary>
		/// The next line made takes its cell from its first item again (ItemWidth, ItemHeight or the template changed).
		/// </summary>
		internal void ForgetCell() => _hasCell = false;

		private bool Rows => _panel.Orientation == Orientation.Horizontal;

		public override Orientation ScrollOrientation => Rows ? Orientation.Vertical : Orientation.Horizontal;

		protected override int GetItemsPerLine() => PerLine;

		internal static bool IsSet(double value) => !double.IsNaN(value) && value > 0;

		/// <summary>
		/// Items per line: the room across (less GroupPadding) divided by the cell, at least 1, at most maximum when set.
		/// </summary>
		internal static int Fit(double room, double cellAcross, int maximum)
		{
			// in floating point, as the room may be infinite; then cut to a whole number
			var fit = Math.Max(1.0, Math.Max(0, room) / cellAcross);
			if (!(fit >= 1))
			{
				fit = 1;
			}
			if (maximum > 0)
			{
				fit = Math.Min(fit, maximum);
			}
			return (int)Math.Min(50000.0, fit);
		}

		/// <summary>
		/// The cell: ItemWidth and ItemHeight where set, the rest from the first item's desired size.
		/// </summary>
		internal static Size CellFrom(Size desired, double itemWidth, double itemHeight) =>
			new Size(IsSet(itemWidth) ? itemWidth : Math.Max(1, desired.Width), IsSet(itemHeight) ? itemHeight : Math.Max(1, desired.Height));

		/// <summary>
		/// The top left of the item in <paramref name="column"/> of a line starting at <paramref name="lineStart"/>.
		/// </summary>
		internal static Point Place(int column, Size cell, Thickness padding, double lineStart, bool rows) => rows
			? new Point(padding.Left + column * cell.Width, lineStart)
			: new Point(lineStart, padding.Top + column * cell.Height);

		private double Across(Size size) => Rows ? size.Width : size.Height;

		private double Room(double breadth) => breadth - (Rows ? _panel.GroupPadding.Left + _panel.GroupPadding.Right : _panel.GroupPadding.Top + _panel.GroupPadding.Bottom);

		private void TakeCell(FrameworkElement view, double breadth)
		{
			double width = _panel.ItemWidth, height = _panel.ItemHeight;
			var room = Math.Max(0, Room(breadth));
			var first = Rows ? new Size(room, double.PositiveInfinity) : new Size(double.PositiveInfinity, room);
			if (IsSet(width))
			{
				first.Width = width;
			}
			if (IsSet(height))
			{
				first.Height = height;
			}
			view.Measure(first);
			_cell = CellFrom(view.DesiredSize, width, height);
			_hasCell = true;
		}

		private protected override Line CreateLine(GeneratorDirection fillDirection, double extentOffset, double availableBreadth, Uno.UI.IndexPath nextVisibleItem)
		{
			var asked = GetFlatItemIndex(nextVisibleItem);
			var count = ItemsControl?.NumberOfItems ?? 0;
			FrameworkElement? made = null;
			if (!_hasCell)
			{
				made = Generator.DequeueViewForItem(asked)!;
				AddView(made, GeneratorDirection.Forward, 0, 0);
				TakeCell(made, availableBreadth);
			}
			PerLine = Fit(Room(availableBreadth), Across(_cell), _panel.MaximumRowsOrColumns);

			// the whole row (or column) the asked item is in
			var first = asked - asked % PerLine;
			var last = Math.Min(count - 1, first + PerLine - 1);
			var lineStart = fillDirection == GeneratorDirection.Forward ? extentOffset : extentOffset - (Rows ? _cell.Height : _cell.Width);
			var items = new (FrameworkElement container, Uno.UI.IndexPath index)[last - first + 1];
			for (var i = first; i <= last; i++)
			{
				var view = i == asked && made != null ? made : Generator.DequeueViewForItem(i)!;
				if (view != made)
				{
					AddView(view, GeneratorDirection.Forward, 0, 0);
				}
				view.Measure(_cell);
				view.GetVirtualizationInformation().Bounds = new Rect(Place(i - first, _cell, _panel.GroupPadding, lineStart, Rows), _cell);
				items[i - first] = (view, Uno.UI.IndexPath.FromRowSection(i, 0));
			}
			return new Line(first, items);
		}

		protected override Rect GetElementArrangeBounds(int elementIndex, Rect containerBounds, Size windowConstraint, Size finalSize) => containerBounds;
	}
}
