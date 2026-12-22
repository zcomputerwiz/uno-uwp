// Modified by WineExplorer on branch wex/uno-ui-7.0.65 (Uno 7.0.65, commit 30034eef): the focused item container is
// held instead of recycled; a removed container that just lost the focus stays in the panel until its LostFocus.
// Changed lines are marked WINEEXPLORER CHANGE; see WINEEXPLORER-CHANGES.md.
#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

using Uno.Extensions;
using Uno.Foundation.Logging;
using _VirtualizingPanelLayout = Microsoft.UI.Xaml.Controls.VirtualizingPanelLayout;

namespace Microsoft.UI.Xaml.Controls
{
	/// <summary>
	/// Handles creation, recycling and binding of items for an <see cref="IVirtualizingPanel"/>.
	/// </summary>
	internal class VirtualizingPanelGenerator
	{
		/// <summary>
		/// Maxmimum number of cached items per DataTemplate group.
		/// </summary>
		private const int MaxCacheLimit = 1024;

		/// <summary>
		/// Minimum number of cached items per DataTemplate group.
		/// </summary>
		private const int MinCacheLimit = 10;

		private const int NoTemplateItemId = -1;
		private const int IsOwnContainerItemId = -2;
		private readonly _VirtualizingPanelLayout _owner;

		/// <summary>
		/// Current cache limit, to be adjusted based on the extent size
		/// </summary>
		private int _cacheLimit = 10;
		/// <summary>
		/// Recycled item containers that can be reused as needed. This is actually multiple caches indexed by template id.
		/// </summary>
		private readonly Dictionary<int, Stack<FrameworkElement>> _itemContainerCache = new Dictionary<int, Stack<FrameworkElement>>();
		/// <summary>
		/// Caching the id is more efficient, and also important in the case of the ItemsSource changing, when the (former) item may no longer be in the new collection.
		///
		/// Key == item index, Value = template id
		/// </summary>
		private readonly Dictionary<int, int> _idCache = new Dictionary<int, int>();

		/// <summary>
		/// Items that have been temporarily scrapped and can be reused without being rebound.
		/// </summary>
		private readonly Dictionary<int, FrameworkElement> _scrapCache = new Dictionary<int, FrameworkElement>();

		// WINEEXPLORER CHANGE (wex/uno-ui-7.0.65): the focused container is never recycled. As WinUI's
		// ModernCollectionBasePanel does with its "garbage section", a container that holds the focus when its line
		// leaves the extended viewport stays a child of the panel, bound to its item, and is arranged off screen until
		// it loses the focus or its item is removed; when its index is materialized again it is handed back instead of a
		// second container. Recycling it unloaded it, and Control.OnUnloaded moved the focus to the next focusable
		// element and brought that into view, which undid the scroll that had recycled it.
		private FrameworkElement? _held;
		private int _heldIndex = -1;
		private RoutedEventHandler? _heldLostFocus;

		/// <summary>
		/// The focused container kept out of the materialized lines, if any; the layout arranges it off screen.
		/// </summary>
		internal FrameworkElement? HeldContainer => _held;

		// WINEEXPLORER CHANGE (BXAML-36): containers whose item is being removed and that lost the focus just before;
		// their LostFocus is still to be raised (see RecycleViewForItem)
		private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> s_lostFocusPending = new();
		private static readonly object s_pending = new();

		/// <summary>
		/// WINEEXPLORER CHANGE (BXAML-36): <paramref name="container"/>, whose item is being removed, lost the focus; its
		/// LostFocus is raised later from the dispatcher, so when it is recycled it stays a child of the panel until then.
		/// </summary>
		internal static void KeepForLostFocus(FrameworkElement container) => s_lostFocusPending.AddOrUpdate(container, s_pending);

		// WINEEXPLORER CHANGE (BXAML-36): containers kept in the panel, hidden and without an item, until their LostFocus
		private static readonly global::System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> s_waitingForLostFocus = new();

		/// <summary>
		/// WINEEXPLORER CHANGE (BXAML-36): whether <paramref name="container"/> is a panel child only until its LostFocus
		/// has been raised (it has no item; index repair leaves it alone).
		/// </summary>
		internal static bool IsWaitingForLostFocus(DependencyObject container) => container is FrameworkElement fe && s_waitingForLostFocus.TryGetValue(fe, out _);

		private ItemsControl? ItemsControl => _owner.ItemsControl;

		public VirtualizingPanelGenerator(_VirtualizingPanelLayout owner)
		{
			_owner = owner;
		}

		/// <summary>
		/// Sets the items cache limit per DataTemplate group
		/// </summary>
		internal int CacheLimit
		{
			get => _cacheLimit;
			set
			{
				_cacheLimit = Math.Max(Math.Min(value, MaxCacheLimit), MinCacheLimit);

				PurgeCache();
			}
		}

		private void PurgeCache()
		{
			foreach (var cache in _itemContainerCache)
			{
				while (cache.Value.Count > _cacheLimit)
				{
					DiscardContainer(cache.Value.Pop());
				}
			}
		}

		/// <summary>
		/// Returns a container view bound to the item at <paramref name="index"/>, recycling an available view if possible, or creating a new container if not.
		/// </summary>
		public FrameworkElement? DequeueViewForItem(int index)
		{
			// The held focused container is still bound to its item: hand it back as it is (WINEEXPLORER CHANGE), for
			// the index its item has now. That is the container's IndexForItemContainer, which ListViewBase repairs as
			// soon as the collection changes; _heldIndex follows the changes only in measure, and this also runs outside
			// it (OnScrollChanged, ScrollIntoView with a change pending), so _heldIndex serves only the bookkeeping of
			// removals and release
			if (_held is { } held
				&& held.GetValue(ItemsControl.IndexForItemContainerProperty) is int boundIndex && boundIndex == index)
			{
				Unhold();
				return held;
			}

			//Try scrap first to save rebinding view
			var scrapped = TryGetScrappedContainer(index);
			if (scrapped != null)
			{
				if (this.Log().IsEnabled(LogLevel.Debug))
				{
					this.Log().Debug($"DequeueViewForItem: Using scrapped for index:{index}");
				}
				return scrapped;
			}

			var id = GetItemId(index);

			var container = TryDequeueCachedContainer(id);
			if (this.Log().IsEnabled(LogLevel.Debug))
			{
				this.Log().LogDebug($"{GetMethodTag()} item={index} container={container} PreviousDC={container?.DataContext}");
			}
			if (container == null)
			{
				if (this.Log().IsEnabled(LogLevel.Debug))
				{
					this.Log().Debug($"DequeueViewForItem: Creating for index:{index}");
				}
				container = ItemsControl?.GetContainerForIndex(index) as FrameworkElement;
			}
			else
			{
				if (this.Log().IsEnabled(LogLevel.Debug))
				{
					this.Log().Debug($"DequeueViewForItem: Using cached for index:{index}");
				}
			}

			ItemsControl?.PrepareContainerForIndex(container, index);

			return container;
		}

		/// <summary>
		/// Try to retrieve a cached container for a given template <paramref name="id"/>. Returns null if none is available.
		/// </summary>
		private FrameworkElement? TryDequeueCachedContainer(int id)
		{
			if (id == IsOwnContainerItemId)
			{
				// If item is its own container, we shouldn't try to recycle another container
				return null;
			}

			if (_itemContainerCache.TryGetValue(id, out var cache))
			{
				if (cache.Count > 0)
				{
					var cachedView = cache.Pop();
					cachedView.Visibility = Visibility.Visible;
					s_lostFocusPending.Remove(cachedView); // WINEEXPLORER CHANGE (BXAML-36): a reused container carries no mark
					return cachedView;
				}
			}

			return null;
		}

		/// <summary>
		/// Try to retrieve a temporarily-scrapped container for given item <paramref name="index"/>. Returns null if none is available.
		/// </summary>
		private FrameworkElement? TryGetScrappedContainer(int index)
		{
			if (_scrapCache.TryGetValue(index, out var container))
			{
				_scrapCache.Remove(index);

				return container;
			}

			return null;
		}

		/// <summary>
		/// Return a container to the reuse pool once it has finished being displayed.
		/// </summary>
		/// <param name="container">The item container to recycle.</param>
		/// <param name="index">The item index that the container was being used for.</param>
		/// <param name="clearContainer">Clears the container DataContext, used when the container is associated when an item is removed</param>
		public void RecycleViewForItem(FrameworkElement container, int index, bool clearContainer)
		{
			// WINEEXPLORER CHANGE (BXAML-36): the mark is consumed by the first recycle, whichever path it takes, so that a
			// container cached still marked (after a Reset, say) is not deferred later for another item
			var lostFocusPending = s_lostFocusPending.TryGetValue(container, out _);
			if (lostFocusPending)
			{
				s_lostFocusPending.Remove(container);
			}

			// The item is still there and its container holds the focus: keep it (WINEEXPLORER CHANGE)
			if (!clearContainer && container != _held && HasFocus(container))
			{
				Hold(container, index);
				return;
			}

			var id = GetItemId(index);

			if (id != IsOwnContainerItemId) //If container was the item, it shouldn't be reycled
			{
				if (this.Log().IsEnabled(LogLevel.Debug))
				{
					this.Log().LogDebug($"{GetMethodTag()} container={container} index={index}");
				}

				var cache = _itemContainerCache.FindOrCreate(id, () => new Stack<FrameworkElement>());

				if (clearContainer && lostFocusPending && !HasFocus(container) && container.Parent is Panel focusParent)
				{
					// WINEEXPLORER CHANGE (BXAML-36): the focus left this container just before its item was removed, and
					// Uno raises LostFocus from the dispatcher (normal priority). Until that has run, the container stays a
					// child of the panel, hidden and without an item, and out of the cache (the next layout would reuse it
					// for another item and take it out again), so that the event reaches the list from "a container
					// without an item", as on Windows. Then it is recycled as usual. The callback is queued at normal
					// priority too: the dispatcher runs one priority first in, first out, and the focus change queued its
					// LostFocus items before this (when the focus moved, before the removed container was recycled), so
					// they run first; at low priority, steady normal-priority work could hold it back indefinitely.
					ItemsControl?.CleanUpContainer(container);
					container.Visibility = Visibility.Collapsed;
					s_waitingForLostFocus.AddOrUpdate(container, s_pending);
					_ = global::Windows.UI.Core.CoreDispatcher.Main.RunAsync(global::Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
					{
						s_waitingForLostFocus.Remove(container);
						if (container.Parent == focusParent)
						{
							focusParent.Children.Remove(container);
						}
						if (container.Parent is null && cache.Count < CacheLimit && !cache.Contains(container))
						{
							cache.Push(container);
						}
					});
				}
				else if (cache.Count < CacheLimit)
				{
					cache.Push(container);

					if (clearContainer)
					{
						ItemsControl?.CleanUpContainer(container);
					}
					else
					{
						// https://github.com/unoplatform/uno/issues/11957
						container.PrepareForRecycle();
					}

					if (container.Parent is Panel parent)
					{
						parent.Children.Remove(container);
					}
				}
				else
				{
					// Cache is full, remove the view
					DiscardContainer(container);
				}
			}
			else
			{
				// Non-generated containers cannot be recycled as they
				// are placed at specific positions.

				if (this.Log().IsEnabled(LogLevel.Debug))
				{
					this.Log().LogDebug($"{GetMethodTag()} itemIsItsOwnContainer container={container} index={index}");
				}

				DiscardContainer(container);
			}
		}

		/// <summary>
		/// True if the focused element is <paramref name="container"/> or inside it.
		/// </summary>
		internal static bool HasFocus(FrameworkElement container)
		{
			if (container.XamlRoot is not { } root)
			{
				return false;
			}

			for (var element = Input.FocusManager.GetFocusedElement(root) as DependencyObject; element != null; element = Media.VisualTreeHelper.GetParent(element))
			{
				if (ReferenceEquals(element, container))
				{
					return true;
				}
			}

			return false;
		}

		private void Hold(FrameworkElement container, int index)
		{
			// Only one element has the focus; a container still held lost it, and its LostFocus is not handled yet
			ReleaseHeld();

			if (this.Log().IsEnabled(LogLevel.Debug))
			{
				this.Log().LogDebug($"{GetMethodTag()} holding the focused container={container} index={index}");
			}

			_held = container;
			_heldIndex = index;
			_heldLostFocus = (s, e) =>
			{
				if (_held == container && !HasFocus(container))
				{
					ReleaseHeld();
				}
			};
			container.LostFocus += _heldLostFocus;
		}

		private void Unhold()
		{
			if (_held is { } held && _heldLostFocus is { } handler)
			{
				held.LostFocus -= handler;
			}

			_held = null;
			_heldIndex = -1;
			_heldLostFocus = null;
		}

		/// <summary>
		/// Recycles the held container, if any: it lost the focus, or the panel is rebuilt.
		/// </summary>
		internal void ReleaseHeld(bool clearContainer = false)
		{
			if (_held is { } held)
			{
				var index = _heldIndex;
				Unhold();

				if (this.Log().IsEnabled(LogLevel.Debug))
				{
					this.Log().LogDebug($"{GetMethodTag()} container={held} index={index} clearContainer={clearContainer}");
				}

				// Without clearContainer, one that has the focus again is held again by the focus check
				RecycleViewForItem(held, index, clearContainer);
			}
		}

		/// <summary>
		/// Completely remove an item container that will not be reused again.
		/// </summary>
		private void DiscardContainer(FrameworkElement container)
		{
			if (container.Parent is Panel parent)
			{
				// Clear the container's Content and DataContext
				ItemsControl?.CleanUpContainer(container);

				parent.Children.Remove(container);
			}
		}

		/// <summary>
		/// Send view to temporary scrap. Intended for use during lightweight layout rebuild. Views in scrap will be reused without being rebound if a view for that position is requested.
		/// </summary>
		/// <param name="container">The item container to scrap</param>
		/// <param name="index">The item index that the container is currently bound to</param>
		public void ScrapViewForItem(FrameworkElement container, int index)
		{
			// Scrapping is the ONE container handoff that does not unlink from the panel -- the container stays a
			// child so it can be picked straight back up by DequeueViewForItem(). That makes a silent overwrite
			// here unrecoverable: the displaced container would be in no cache and no materialized line, yet still
			// be a child of the panel, so it would never be recycled and never be re-arranged again, while
			// RepairIndices() kept re-stamping it with a current index. Recycle it instead, which unlinks it.
			if (_scrapCache.TryGetValue(index, out var displaced) && displaced != container)
			{
				if (this.Log().IsEnabled(LogLevel.Debug))
				{
					this.Log().LogDebug($"{GetMethodTag()} two containers claim index={index}; recycling the displaced one");
				}

				RecycleViewForItem(displaced, index, clearContainer: true);
			}

			_scrapCache[index] = container;
		}

		/// <summary>
		/// Empty scrap, this should be called after a lightweight layout rebuild.
		/// </summary>
		public void ClearScrappedViews()
		{
			foreach (var kvp in _scrapCache)
			{
				RecycleViewForItem(kvp.Value, kvp.Key, clearContainer: false);
			}

			_scrapCache.Clear();
		}

		/// <summary>
		/// Update cache indices for pending collection updates.
		/// </summary>
		public void UpdateForCollectionChanges(Queue<CollectionChangedOperation> collectionChanges)
		{
			var scrapCacheCopy = _scrapCache.ToList();
			_scrapCache.Clear();
			foreach (var kvp in scrapCacheCopy)
			{
				if (CollectionChangedOperation.Offset(kvp.Key, collectionChanges) is int finalNewIndexValue)
				{
					// Same overwrite hazard as ScrapViewForItem(): two pre-change indices can remap onto one
					// post-change index, and the loser would be orphaned in the panel's Children. Recycle it.
					if (_scrapCache.TryGetValue(finalNewIndexValue, out var displaced) && displaced != kvp.Value)
					{
						RecycleViewForItem(displaced, finalNewIndexValue, clearContainer: true);
					}

					_scrapCache[finalNewIndexValue] = kvp.Value;
				}
				else
				{
					// Item has been removed, take out container from scrap so that we don't reuse it without rebinding.
					// Note: we update scrap before _idCache, so we can access the correct, cached template id in RecycleViewForItem()
					// We also ensure that the container is cleared up so that we don't leak references
					RecycleViewForItem(kvp.Value, kvp.Key, clearContainer: true);
				}
			}

			// The held focused container follows its item; if the item was removed, the container goes, as a visible one
			// would (WINEEXPLORER CHANGE). Before _idCache, so that RecycleViewForItem() finds its template id.
			if (_held != null)
			{
				if (CollectionChangedOperation.Offset(_heldIndex, collectionChanges) is int heldNewIndex)
				{
					_heldIndex = heldNewIndex;
				}
				else
				{
					ReleaseHeld(clearContainer: true);
				}
			}

			var idCacheCopy = _idCache.ToList();
			_idCache.Clear();
			foreach (var kvp in idCacheCopy)
			{
				if (CollectionChangedOperation.Offset(kvp.Key, collectionChanges) is int finalNewIndexValue)
				{
					_idCache[finalNewIndexValue] = kvp.Value;
				}
				// else - item has been removed, the cached id is no longer valid so we don't restore it
			}
		}

		/// <summary>
		/// Get the container reuse ID associated with the item <paramref name="index"/>, based on the template associated with it (eg if <see cref="ItemsControl.ItemTemplateSelector"/> is set)
		/// </summary>
		private int GetItemId(int index)
		{
			if (_idCache.TryGetValue(index, out var value))
			{
				return value;
			}
			var item = ItemsControl?.GetItemFromIndex(index);
			var template = ItemsControl?.ResolveItemTemplate(item);
			var isOwnContainer = ItemsControl?.IsItemItsOwnContainer(item) ?? false;
			var id = isOwnContainer ? IsOwnContainerItemId
				: template?.GetHashCode() ?? NoTemplateItemId;
			_idCache.Add(index, id);

			return id;
		}

		private string GetMethodTag([CallerMemberName] string caller = "")
			=> $"{nameof(VirtualizingPanelGenerator)}.{caller}()";

		internal void ClearIdCache()
		{
			_idCache.Clear();
		}
	}
}

