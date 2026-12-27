// Modified by WineExplorer contributors, 2026 (Apache License 2.0, section 4(b)); see WINEEXPLORER-CHANGES.md.
#if UNO_REFERENCE_API
#pragma warning disable 108 // new keyword hiding
#pragma warning disable 114 // new keyword hiding
using System;
using System.Collections.Generic;
using Windows.Foundation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Uno.Foundation.Logging;

namespace Microsoft.UI.Xaml.Controls
{
	public partial class ListViewBase
	{
		private int PageSize
		{
			get
			{
				if (VirtualizingPanel is null)
				{
					return 0;
				}

				var layouter = VirtualizingPanel.GetLayouter();
				var firstVisibleIndex = layouter.FirstVisibleIndex;
				var lastVisibleIndex = layouter.LastVisibleIndex;
				if (lastVisibleIndex == -1)
				{
					return 0;
				}

				return lastVisibleIndex - firstVisibleIndex + 1;
			}
		}

		private void AddItems(int firstItem, int count, int section)
		{
			if (VirtualizingPanel != null)
			{
				VirtualizingPanel.GetLayouter().AddItems(firstItem, count, section);
			}
			else
			{
				Refresh();
			}
		}

		private void RemoveItems(int firstItem, int count, int section)
		{
			if (VirtualizingPanel != null)
			{
				VirtualizingPanel.GetLayouter().RemoveItems(firstItem, count, section);
			}
			else
			{
				Refresh();
			}
		}

		private void MoveItems(int oldFirstItem, int newFirstItem, int count, int section)
		{
			if (VirtualizingPanel != null)
			{
				VirtualizingPanel.GetLayouter().MoveItems(oldFirstItem, newFirstItem, count, section);
			}
			else
			{
				Refresh();
			}
		}

		private void AddGroup(int groupIndexInView)
		{
			Refresh();
		}

		private void RemoveGroup(int groupIndexInView)
		{
			Refresh();
		}

		private void ReplaceGroup(int groupIndexInView)
		{
			Refresh();
		}

		// WINEEXPLORER CHANGE (BXAML-19): the header of the group if it is materialized (was NotImplementedException)
		private ContentControl ContainerFromGroupIndex(int groupIndex) => VirtualizingPanel?.GetLayouter()?.GetGroupHeaderContainer(AdjustGroupIndexForHidesIfEmpty(groupIndex));

		private void TryLoadMoreItems()
		{
			if (VirtualizingPanel.GetLayouter() is { } layouter)
			{
				TryLoadMoreItems(layouter.LastVisibleIndex);
			}
		}

#if __SKIA__
		/// <summary>
		/// WINEEXPLORER CHANGE (BXAML-19): an arrow key in a grouped list. As on Windows 10, the headers are stops between the
		/// items, that of an empty group too, and the selection stays while one has the focus. False when the key goes to
		/// an item; <paramref name="index"/> is then the index the move starts from (from a header, the one beside it).
		/// </summary>
		private bool TryMoveFocusToGroupHeader(int offset, ref int index)
		{
			if (!IsGrouping || VirtualizingPanel?.GetLayouter() is not { } layouter || XamlRoot is not { } root)
			{
				return false;
			}

			int target;
			if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is ListViewBaseHeaderItem focused && layouter.GetSectionFromHeader(focused) is var section and >= 0)
			{
				if (offset > 0)
				{
					if (GetDisplayGroupCount(section) > 0)
					{
						index = GetIndexFromIndexPath(Uno.UI.IndexPath.FromRowSection(0, section)) - offset;
						return false;
					}
					target = section + 1;
				}
				else
				{
					if (section > 0 && GetDisplayGroupCount(section - 1) is var count and > 0)
					{
						index = GetIndexFromIndexPath(Uno.UI.IndexPath.FromRowSection(count - 1, section - 1)) - offset;
						return false;
					}
					target = section - 1;
				}

				if (target < 0 || target >= NumberOfDisplayGroups)
				{
					return true; // the first or the last header: the focus stays
				}
			}
			else
			{
				if (index < 0 || GetIndexPathFromIndex(index) is not { } path)
				{
					return false;
				}
				if (offset < 0 && path.Row == 0)
				{
					target = path.Section;
				}
				else if (offset > 0 && path.Row == GetDisplayGroupCount(path.Section) - 1)
				{
					target = path.Section + 1;
				}
				else
				{
					return false;
				}
			}

			// no header (no GroupStyle, or not materialized): on to the item beyond it
			return layouter.GetGroupHeaderContainer(target) is { } header && header.Focus(FocusState.Keyboard);
		}
#endif

		public void ScrollIntoView(object item) => ScrollIntoView(item, ScrollIntoViewAlignment.Default);

		public void ScrollIntoView(object item, ScrollIntoViewAlignment alignment)
		{
			if (ContainerFromItem(item) is UIElement element)
			{
				// The container we want to jump to is already materialized, so just jump to it.
				// This means we're in a non-virtualizing panel or in a virtualizing panel where the container we want is materialized for some reason (e.g. partially in view)
				ScrollIntoViewFastPath(element, alignment);
			}
			else if (VirtualizingPanel?.GetLayouter() is { } layouter)
			{
				layouter.ScrollIntoView(item, alignment);
			}
		}

		private void ScrollIntoViewFastPath(UIElement element, ScrollIntoViewAlignment alignment)
		{
			if (ScrollViewer is { } sv && sv.Presenter is { } presenter)
			{
				var offsetXY = element.TransformToVisual(presenter).TransformPoint(
#if __SKIA__ // Skia correctly doesn't include the offsets in TransformToVisual
					new Point(presenter.HorizontalOffset, presenter.VerticalOffset)
#else
					Point.Zero
#endif
					);

				var orientation = ItemsPanelRoot?.PhysicalOrientation ?? Orientation.Vertical;

				var (elementOffset, elementLength, presenterOffset, presenterViewportLength) =
					orientation is Orientation.Vertical
						? (offsetXY.Y, element.ActualSize.Y, presenter.VerticalOffset, presenter.ViewportHeight)
						: (offsetXY.X, element.ActualSize.X, presenter.HorizontalOffset, presenter.ViewportWidth);

				// WINEEXPLORER CHANGE (BXAML-19): not under the group header that sticks to the viewport's start
				var covered = VirtualizingPanel?.GetLayouter()?.GetStickyHeaderExtent(element) ?? 0;

				if (presenterOffset + covered <= elementOffset && elementOffset + elementLength <= presenterOffset + presenterViewportLength)
				{
					// if the element is within the visible viewport, do nothing.
					return;
				}

				// If we use the above offset directly, the item we want to jump to will be the start of the viewport, i.e. leading.
				// For the default alignment, we move the element to either of the viewport ends (i.e. to the top or the bottom of the
				// viewport. To move to the bottom, we scroll one "viewport page" less. This brings the element's start right after the
				// viewport's length ends we then scroll again by elementLength so that the end of the element is the end of the viewport.
				var newOffset = alignment is ScrollIntoViewAlignment.Default && presenterOffset + covered < elementOffset
					? elementOffset - presenterViewportLength + elementLength
					: elementOffset - covered;

				if (orientation is Orientation.Vertical)
				{
					sv.ScrollToVerticalOffset(newOffset);
				}
				else
				{
					sv.ScrollToHorizontalOffset(newOffset);
				}
			}
		}
	}
}
#endif
