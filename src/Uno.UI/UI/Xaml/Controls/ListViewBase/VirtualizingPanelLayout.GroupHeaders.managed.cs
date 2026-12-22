#nullable enable

// WINEEXPLORER CHANGE (BXAML-19): group headers in the managed list layout. Uno's managed layout walked the items of a
// grouped source section by section but made no header (its native Android and iOS layouts did, and are gone).
//
// A header belongs to the line of the first item of its group and lies before that line along the extent, so the
// rest of the layout keeps thinking in lines of items: a line starts at its first header and ends at its items. The
// header of an empty group that is shown (GroupStyle.HidesIfEmpty false) goes with the next group that has items, or,
// when none follows, after the last item. A source of empty groups only has no line and gets no header yet.
//
// With AreStickyGroupHeadersEnabled (the default of ItemsStackPanel) the header of the group at the viewport's start
// stays there while its items scroll, until the next header, at its own place, pushes it out. Its line may have gone
// by then: the header is then kept outside the lines (_stickyHeader). Places as Windows 10 19045 shows them
// (tests/uwp/xaml/cx-probe of WineExplorer, session groupsticky).

using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Controls.Primitives;
using Uno.UI;
using Windows.Foundation;
using static Microsoft.UI.Xaml.Controls.Primitives.GeneratorDirection;

namespace Microsoft.UI.Xaml.Controls
{
	abstract partial class VirtualizingPanelLayout
	{
		/// <summary>Headers of the lines scrapped for a light rebuild, by section: the rebuild takes them back.</summary>
		private readonly Dictionary<int, ContentControl> _scrappedHeaders = new();
		private readonly Stack<ContentControl> _headerPool = new();
		private const int HeaderPoolLimit = 8;
		private double _lastHeaderExtent;
		/// <summary>The header of the group at the viewport's start while no line holds it.</summary>
		private (ContentControl view, int section)? _stickyHeader;
		/// <summary>The header drawn over the items, wherever it is held.</summary>
		private ContentControl? _raisedHeader;
		/// <summary>The item containers under the sticky header, with the clip that hides what it covers.</summary>
		private readonly Dictionary<FrameworkElement, Media.RectangleGeometry> _coveredItems = new();

		/// <summary>Whether this layout places group headers (one item per line; the wrap grid has no sections yet).</summary>
		private protected virtual bool HasGroupHeaders => false;

		private bool ShowsGroupHeaders
			=> HasGroupHeaders && ItemsControl is { IsGrouping: true } itemsControl && itemsControl.GetGroupStyle() is not null;

		/// <summary>Whether a line holds the header.</summary>
		private bool IsHeaderMaterialized(int section) => GetLineHeader(section) is not null;

		/// <summary>The materialized header of a display section, or null.</summary>
		internal ContentControl? GetGroupHeaderContainer(int section)
			=> GetLineHeader(section) ?? (_stickyHeader is { } sticky && sticky.section == section ? sticky.view : null);

		/// <summary>The display section a header stands for, or -1.</summary>
		internal int GetSectionFromHeader(ContentControl header)
		{
			for (var i = 0; i < _materializedLines.Count; i++)
			{
				foreach (var (view, section) in _materializedLines[i].AllHeaders)
				{
					if (view == header)
					{
						return section;
					}
				}
			}

			if (_stickyHeader is { } sticky && sticky.view == header)
			{
				return sticky.section;
			}

			foreach (var (section, view) in _scrappedHeaders)
			{
				if (view == header)
				{
					return section;
				}
			}

			return -1;
		}

		private ContentControl? GetLineHeader(int section)
		{
			for (var i = 0; i < _materializedLines.Count; i++)
			{
				foreach (var (view, headerSection) in _materializedLines[i].AllHeaders)
				{
					if (headerSection == section)
					{
						return view;
					}
				}
			}

			return null;
		}

		/// <summary>
		/// Before a line that is added at the end: the header of the group that <paramref name="nextItem"/> opens, after
		/// those of the shown empty groups before it. Moves <paramref name="extentOffset"/> past them.
		/// </summary>
		private List<(ContentControl view, int section)>? AddHeadersForward(Uno.UI.IndexPath nextItem, ref double extentOffset)
		{
			if (nextItem.Row != 0 || !ShowsGroupHeaders)
			{
				return null;
			}

			var first = nextItem.Section;
			while (first > 0 && ItemsControl!.GetDisplayGroupCount(first - 1) == 0)
			{
				first--;
			}

			List<(ContentControl view, int section)>? headers = null;
			for (var section = first; section <= nextItem.Section; section++)
			{
				if (IsHeaderMaterialized(section))
				{
					continue;
				}

				var view = GetHeader(section);
				AddView(view, Forward, extentOffset, 0);
				_lastHeaderExtent = GetExtent(view.DesiredSize);
				extentOffset += _lastHeaderExtent;
				(headers ??= new()).Add((view, section));
			}

			return headers;
		}

		/// <summary>After a line was added at the start: the headers before it, if it holds the first item of a group.</summary>
		private List<(ContentControl view, int section)>? AddHeadersBackward(Line line)
		{
			if (!ShowsGroupHeaders)
			{
				return null;
			}

			var opened = -1;
			foreach (var (_, index) in line.Items)
			{
				if (index.Row == 0 && (opened < 0 || index.Section < opened))
				{
					opened = index.Section;
				}
			}
			if (opened < 0)
			{
				return null;
			}

			List<(ContentControl view, int section)>? headers = null;
			var start = GetMeasuredStart(line.FirstView);
			for (var section = opened; section >= 0; section--)
			{
				if (section != opened && ItemsControl!.GetDisplayGroupCount(section) != 0)
				{
					break;
				}
				if (IsHeaderMaterialized(section))
				{
					continue;
				}

				var view = GetHeader(section);
				AddView(view, Backward, start, 0);
				_lastHeaderExtent = GetExtent(view.DesiredSize);
				start -= _lastHeaderExtent;
				(headers ??= new()).Insert(0, (view, section));
			}

			return headers;
		}

		/// <summary>After the line of the source's last item: the headers of the empty groups that follow it.</summary>
		private List<(ContentControl view, int section)>? AddTrailingHeaders(Line line)
		{
			if (!ShowsGroupHeaders || ItemsControl!.GetLastItem() is not { } last || line.LastItem != last)
			{
				return null;
			}

			List<(ContentControl view, int section)>? headers = null;
			var end = GetMeasuredEnd(line.LastView);
			for (var section = last.Section + 1; section < ItemsControl.NumberOfDisplayGroups; section++)
			{
				if (IsHeaderMaterialized(section))
				{
					continue;
				}

				var view = GetHeader(section);
				AddView(view, Forward, end, 0);
				_lastHeaderExtent = GetExtent(view.DesiredSize);
				end += _lastHeaderExtent;
				(headers ??= new()).Add((view, section));
			}

			return headers;
		}

		private ContentControl GetHeader(int section)
		{
			var itemsControl = ItemsControl!;
			var group = itemsControl.GetGroupAtDisplaySection(section)?.Group;

			ContentControl? view;
			if (_stickyHeader is { } sticky && sticky.section == section)
			{
				_stickyHeader = null; // its line is back
				view = sticky.view;
			}
			else if (!_scrappedHeaders.Remove(section, out view))
			{
				view = _headerPool.Count > 0 ? _headerPool.Pop() : itemsControl.GetGroupHeaderContainer(null);
			}

			var style = itemsControl.GetGroupStyle();
			if (style?.HeaderContainerStyle is { } containerStyle)
			{
				if (!ReferenceEquals(view.Style, containerStyle))
				{
					view.Style = containerStyle;
				}
			}
			else if (view.ReadLocalValue(FrameworkElement.StyleProperty) != DependencyProperty.UnsetValue)
			{
				view.ClearValue(FrameworkElement.StyleProperty); // a pooled one, from before the GroupStyle changed
			}

			var template = DataTemplateHelper.ResolveTemplate(style?.HeaderTemplate, style?.HeaderTemplateSelector, group, view);
			if (!ReferenceEquals(view.ContentTemplate, template))
			{
				view.ContentTemplate = template;
			}

			view.DataContext = group;
			view.Content = group;
			return view;
		}

		private void ScrapHeaders(Line line)
		{
			foreach (var (view, section) in line.AllHeaders)
			{
				if (_scrappedHeaders.Remove(section, out var other))
				{
					ReleaseHeader(other);
				}
				_scrappedHeaders[section] = view;
			}
		}

		private void RecycleHeaders(Line line, bool clearContainer)
		{
			if (!clearContainer)
			{
				// one of them may be the sticky header of this layout; the rest go at its end (UpdateCompleted)
				ScrapHeaders(line);
				return;
			}

			foreach (var (view, _) in line.AllHeaders)
			{
				ReleaseHeader(view);
			}
		}

		private bool HasStickyHeaders => AreStickyGroupHeadersEnabled && ShowsGroupHeaders;

		/// <summary>The group at the viewport's start: the last one whose header begins there or before; -1 for none.</summary>
		private int GetSectionAtViewportStart()
		{
			var result = -1;
			var viewportStart = ViewportStart;
			for (var i = 0; i < _materializedLines.Count; i++)
			{
				var line = _materializedLines[i];
				if (line.Headers is { Count: > 0 } headers)
				{
					if (result < 0 && GetMeasuredStart(headers[0].view) > viewportStart)
					{
						return headers[0].section - 1;
					}
				}
				else if (GetMeasuredStart(line.FirstView) <= viewportStart || result < 0)
				{
					result = Math.Max(result, line.FirstItem.Section);
				}

				foreach (var (view, section) in line.AllHeaders)
				{
					if (GetMeasuredStart(view) <= viewportStart)
					{
						result = Math.Max(result, section);
					}
				}

				if (GetMeasuredStart(line.StartView) > viewportStart)
				{
					break;
				}
			}

			return result;
		}

		/// <summary>
		/// At the end of a layout: the header of the group at the viewport's start, when its line is not there, is taken
		/// from the scrapped ones or made.
		/// </summary>
		private void UpdateStickyHeader()
		{
			var section = HasStickyHeaders ? GetSectionAtViewportStart() : -1;
			if (section >= 0 && _stickyHeader is { } current && current.section == section && !IsHeaderMaterialized(section))
			{
				return;
			}

			ReleaseStickyHeader();
			if (section >= 0 && !IsHeaderMaterialized(section))
			{
				var intercept = OwnerPanel.ShouldInterceptInvalidate;
				OwnerPanel.ShouldInterceptInvalidate = true;
				var view = GetHeader(section);
				AddView(view, Backward, ViewportStart, 0);
				_stickyHeader = (view, section);
				OwnerPanel.ShouldInterceptInvalidate = intercept;
			}
		}

		/// <summary>Another header sticks now: the last one goes, or waits out of view if it has the focus.</summary>
		private void ReleaseStickyHeader()
		{
			if (_stickyHeader is { } sticky)
			{
				_stickyHeader = null;
				if (_scrappedHeaders.Remove(sticky.section, out var other))
				{
					ReleaseHeader(other);
				}
				_scrappedHeaders[sticky.section] = sticky.view; // ClearScrappedHeaders decides
			}
		}

		/// <summary>The items were reset: no header keeps its group, not even one that has the focus.</summary>
		private void ReleaseKeptHeaders()
		{
			if (_stickyHeader is { } sticky)
			{
				_stickyHeader = null;
				ReleaseHeader(sticky.view);
			}

			var views = new List<ContentControl>(_scrappedHeaders.Values);
			_scrappedHeaders.Clear();
			foreach (var view in views)
			{
				ReleaseHeader(view);
			}
		}

		/// <summary>After the lines are arranged: the header at the viewport's start, over the items.</summary>
		private void ArrangeStickyHeader(Size finalSize, Size window)
		{
			foreach (var kept in _scrappedHeaders.Values)
			{
				kept.Arrange(new Rect(-UncoveredExtent, -UncoveredExtent, kept.DesiredSize.Width, kept.DesiredSize.Height));
			}

			var section = HasStickyHeaders ? GetSectionAtViewportStart() : -1;
			var view = section < 0 ? null
				: GetGroupHeaderContainer(section);

			if (_raisedHeader != view)
			{
				_raisedHeader?.ClearValue(Canvas.ZIndexProperty);
				_raisedHeader = view;
				if (view is not null)
				{
					Canvas.SetZIndex(view, 1);
				}
			}

			if (view is null)
			{
				ClipCoveredItems(double.NegativeInfinity);
				return;
			}

			var start = ViewportStart;
			if (GetLineHeader(section + 1) is { } next)
			{
				start = Math.Min(start, GetMeasuredStart(next) - GetExtent(view.DesiredSize));
			}

			// the arranged place only: the bounds stay those of the header's own place, which the lines are measured by
			var bounds = GetBoundsForElement(view);
			if (IsHorizontal)
			{
				bounds.X = start;
			}
			else
			{
				bounds.Y = start;
			}
			view.Arrange(GetElementArrangeBounds(-1, bounds, window, finalSize));
			ClipCoveredItems(start + GetExtent(view.DesiredSize));
		}

		/// <summary>
		/// The header's own background is transparent: Windows does not draw the items under it, up to the end of its
		/// margin (<paramref name="headerEnd"/>).
		/// </summary>
		private void ClipCoveredItems(double headerEnd)
		{
			List<FrameworkElement>? uncovered = null;
			foreach (var container in _coveredItems.Keys)
			{
				(uncovered ??= new()).Add(container);
			}

			for (var i = 0; i < _materializedLines.Count; i++)
			{
				var line = _materializedLines[i];
				if (GetMeasuredStart(line.FirstView) >= headerEnd)
				{
					break;
				}

				foreach (var (container, _) in line.Items)
				{
					var ours = _coveredItems.TryGetValue(container, out var geometry);
					if (!ours && container.Clip is not null)
					{
						continue; // the application's own
					}

					var margin = container.Margin;
					var covered = Math.Max(0, headerEnd - GetMeasuredStart(container) - (IsHorizontal ? margin.Left : margin.Top));
					var rect = IsHorizontal
						? new Rect(covered, -UncoveredExtent, UncoveredExtent, 2 * UncoveredExtent)
						: new Rect(-UncoveredExtent, covered, 2 * UncoveredExtent, UncoveredExtent);
					uncovered?.Remove(container);
					if (!ours)
					{
						container.Clip = _coveredItems[container] = new Media.RectangleGeometry { Rect = rect };
					}
					else if (geometry!.Rect != rect)
					{
						geometry.Rect = rect;
					}
				}
			}

			if (uncovered is not null)
			{
				foreach (var container in uncovered)
				{
					if (_coveredItems.Remove(container, out var geometry) && container.Clip == geometry)
					{
						container.Clip = null;
					}
				}
			}
		}

		private const double UncoveredExtent = 100000;

		/// <summary>
		/// The first and the last item in view, as ItemsStackPanel reports them on Windows: those that begin before the
		/// viewport's end, and end after its start and after the sticky header with its margin. -1 for none.
		/// </summary>
		internal (int First, int Last) GetItemsInView()
		{
			var start = ViewportStart;
			var section = HasStickyHeaders ? GetSectionAtViewportStart() : -1;
			if (section >= 0 && GetGroupHeaderContainer(section) is { } view)
			{
				start += GetExtent(view.DesiredSize);
				if (GetLineHeader(section + 1) is { } next)
				{
					start = Math.Max(ViewportStart, Math.Min(start, GetMeasuredStart(next)));
				}
			}

			var (first, last) = (-1, -1);
			for (var i = 0; i < _materializedLines.Count; i++)
			{
				var line = _materializedLines[i];
				if (GetMeasuredEnd(line.LastView) > start && GetMeasuredStart(line.FirstView) < ViewportEnd)
				{
					first = first < 0 ? line.FirstItemFlat : Math.Min(first, line.FirstItemFlat);
					last = Math.Max(last, line.FirstItemFlat + line.Items.Length - 1);
				}
			}

			return (first, last);
		}

		/// <summary>What the sticky header covers at the viewport's start when the items of a group are there.</summary>
		private double GetStickyHeaderExtent(int section)
		{
			if (!HasStickyHeaders)
			{
				return 0;
			}

			return GetGroupHeaderContainer(section) is { } view ? GetExtent(view.DesiredSize) : _lastHeaderExtent;
		}

		/// <summary>The same for a materialized item container, for a scroll that brings it into view.</summary>
		internal double GetStickyHeaderExtent(DependencyObject container)
		{
			var index = ItemsControl?.IndexFromContainer(container) ?? -1;
			return index >= 0 && ItemsControl!.GetIndexPathFromIndex(index) is { } path ? GetStickyHeaderExtent(path.Section) : 0;
		}

		/// <summary>
		/// Before a layout from a new place in a grouped list: the item at an offset, with every line of average and every
		/// header of the last header's extent.
		/// </summary>
		private void SetGroupedSeed(double offset)
		{
			var itemsControl = ItemsControl!;
			var perLine = GetItemsPerLine();
			var header = ShowsGroupHeaders ? _lastHeaderExtent : 0;
			var start = 0d;
			Uno.UI.IndexPath? found = null;
			for (var section = 0; section < itemsControl.NumberOfDisplayGroups; section++)
			{
				var count = itemsControl.GetDisplayGroupCount(section);
				var lines = (count + perLine - 1) / perLine;
				var end = start + header + lines * _averageLineHeight;
				if (count > 0)
				{
					var line = Math.Clamp((int)((offset - start - header) / _averageLineHeight), 0, lines - 1);
					found = Uno.UI.IndexPath.FromRowSection(line * perLine, section);
					if (offset < end)
					{
						break;
					}
				}
				start = end;
			}

			if (found is { } path)
			{
				SetGroupedSeed(path);
			}
		}

		/// <summary>The same from an item. Returns the item's estimated start.</summary>
		private double SetGroupedSeed(Uno.UI.IndexPath path)
		{
			var itemsControl = ItemsControl!;
			var perLine = GetItemsPerLine();
			var header = ShowsGroupHeaders ? _lastHeaderExtent : 0;
			var start = 0d;
			var emptyBefore = 0;
			for (var section = 0; section < path.Section; section++)
			{
				var count = itemsControl.GetDisplayGroupCount(section);
				start += header + (count + perLine - 1) / perLine * _averageLineHeight;
				emptyBefore = count == 0 ? emptyBefore + 1 : 0;
			}
			start += header + path.Row / perLine * _averageLineHeight;

			// a layout from the first item of a group places the headers before it first
			var lineStart = path.Row == 0 ? start - header * (1 + emptyBefore) : start;
			var before = path.Row > 0
				? Uno.UI.IndexPath.FromRowSection(path.Row - 1, path.Section)
				: itemsControl.GetNextItemIndex(path, -1) ?? Uno.UI.IndexPath.FromRowSection(-1, path.Section);
			SetDynamicSeed(before, lineStart);
			return start;
		}

		/// <summary>The headers that the rebuild did not take back.</summary>
		private void ClearScrappedHeaders()
		{
			if (_scrappedHeaders.Count == 0)
			{
				return;
			}

			// one that has the focus, or a control inside it, stays, out of view (ArrangeStickyHeader), until its line is back or the focus has left
			var sections = new List<int>(_scrappedHeaders.Keys);
			foreach (var section in sections)
			{
				if (_scrappedHeaders.TryGetValue(section, out var view) && !VirtualizingPanelGenerator.HasFocus(view))
				{
					_scrappedHeaders.Remove(section);
					ReleaseHeader(view);
				}
			}
		}

		private void ReleaseHeader(ContentControl view)
		{
			if (view.Parent is Panel parent)
			{
				parent.Children.Remove(view);
			}

			if (_raisedHeader == view)
			{
				view.ClearValue(Canvas.ZIndexProperty);
				_raisedHeader = null;
			}
			view.Content = null;
			view.DataContext = null;
			if (_headerPool.Count < HeaderPoolLimit)
			{
				_headerPool.Push(view);
			}
		}

		/// <summary>The headers after the last item of <paramref name="lastSection"/>, by the last header's extent.</summary>
		private double EstimateRemainingHeadersExtent(int lastSection)
		{
			if (!ShowsGroupHeaders || _lastHeaderExtent <= 0)
			{
				return 0;
			}

			if (GetLastMaterializedLine() is { TrailingHeaders: not null } line)
			{
				return GetMeasuredEnd(line.EndView) - GetMeasuredEnd(line.LastView);
			}

			return Math.Max(0, ItemsControl!.NumberOfDisplayGroups - 1 - lastSection) * _lastHeaderExtent;
		}
	}
}
