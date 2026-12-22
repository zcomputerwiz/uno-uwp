#nullable enable

// WINEEXPLORER CHANGE (BXAML-19): group headers in the managed list layout. Uno's managed layout walked the items of a
// grouped source section by section but made no header (its native Android and iOS layouts did, and are gone).
//
// A header belongs to the line of the first item of its group and lies before that line along the extent, so the
// rest of the layout keeps thinking in lines of items: a line starts at its first header and ends at its items. The
// header of an empty group that is shown (GroupStyle.HidesIfEmpty false) goes with the next group that has items, or,
// when none follows, after the last item. A source of empty groups only has no line and gets no header yet.

using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Controls.Primitives;
using Uno.UI;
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

		/// <summary>Whether this layout places group headers (one item per line; the wrap grid has no sections yet).</summary>
		private protected virtual bool HasGroupHeaders => false;

		private bool ShowsGroupHeaders
			=> HasGroupHeaders && ItemsControl is { IsGrouping: true } itemsControl && itemsControl.GetGroupStyle() is not null;

		private bool IsHeaderMaterialized(int section) => GetGroupHeaderContainer(section) is not null;

		/// <summary>The materialized header of a display section, or null.</summary>
		internal ContentControl? GetGroupHeaderContainer(int section)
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

			if (!_scrappedHeaders.Remove(section, out var view))
			{
				view = _headerPool.Count > 0 ? _headerPool.Pop() : itemsControl.GetGroupHeaderContainer(null);
			}

			var style = itemsControl.GetGroupStyle();
			if (style?.HeaderContainerStyle is { } containerStyle && !ReferenceEquals(view.Style, containerStyle))
			{
				view.Style = containerStyle;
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

		private void RecycleHeaders(Line line)
		{
			foreach (var (view, _) in line.AllHeaders)
			{
				ReleaseHeader(view);
			}
		}

		/// <summary>The headers that the rebuild did not take back.</summary>
		private void ClearScrappedHeaders()
		{
			if (_scrappedHeaders.Count == 0)
			{
				return;
			}

			var views = new List<ContentControl>(_scrappedHeaders.Values);
			_scrappedHeaders.Clear();
			foreach (var view in views)
			{
				ReleaseHeader(view);
			}
		}

		private void ReleaseHeader(ContentControl view)
		{
			if (view.Parent is Panel parent)
			{
				parent.Children.Remove(view);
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
