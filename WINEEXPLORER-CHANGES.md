# WineExplorer changes to Uno.UI and Uno.UI.Composition 7.0.65

This branch, `wex/uno-ui-7.0.65`, is Uno Platform's `release/stable/7.0` at commit
30034eefe42ecf5f3e3fff7d49a05340aaa0152e, the commit the Uno.WinUI 7.0.65 NuGet package was built from, with the
changes below. Uno Platform is licensed under the Apache License 2.0 (`License.md`); these are the changes required
by its section 4(b). Each changed file carries a notice at its top (`build-uno-ui.ps1` checks it); lines changed for one of the
earlier points are marked `WINEEXPLORER CHANGE`.

WineExplorer builds `Uno.UI.dll` and `Uno.UI.Composition.dll` (net10.0) from this branch and ships them in place of the package's;
every other Uno assembly is the unchanged 7.0.65 package. Their members that other assemblies can use are all kept
(`check-members.ps1`).

## Changes

1. The focused item container is held instead of recycled
   (`src/Uno.UI/UI/Xaml/Controls/ListViewBase/VirtualizingPanelGenerator.managed.cs`,
   `src/Uno.UI/UI/Xaml/Controls/ListViewBase/VirtualizingPanelLayout.managed.cs`).
   - Before: when a line left the extended viewport, its containers were recycled even if one had the keyboard focus.
     That unloaded it, and `Control.OnUnloaded` moved the focus to the next focusable element and brought it into
     view. A `ChangeView` to the end of a long list came back to the top, and the mouse wheel dragged the focus
     along with the scroll.
   - Now, as WinUI's `ModernCollectionBasePanel` does with its "garbage section", a container that has the focus
     stays a child of the panel, bound to its item, and is arranged far off screen:
     - when its item's index is materialized again, `DequeueViewForItem` hands it back instead of making a second
       container. The index is the container's `IndexForItemContainer`, which `ListViewBase` repairs as soon as the
       collection changes, so this holds outside measure too (scrolling, `ScrollIntoView` with a change pending);
       the generator's own count of the index (updated in measure) serves only removals and release;
     - it is recycled when it loses the focus, when its item is removed, or when the items are reset;
     - its index follows collection changes.
2. Several items per line (`VirtualizingPanelLayout.managed.cs`), for a layout whose `GetItemsPerLine()` is above 1:
   - a large scroll seeds the refill with the first item of the line at the offset (it took the line number for an
     item index);
   - the extent estimate counts the remaining items' lines rounded up (it counted
     `remainingItems / itemsPerLine + remainingItems % itemsPerLine`, too many lines whenever the remainder is above 1).
   - the panel's breadth reaches the end of each line's last item, from its place across the line (it was the first
     item's breadth);
   - `ScrollIntoView` to an item not materialized estimates the offset of its line (it multiplied the item index by
     the line height).
   With one item per line, as in `ItemsStackPanel`, all four give the same results as before.
3. `WrapGridLayout` (new, internal, `src/Uno.UI/UI/Xaml/Controls/ListViewBase/WrapGridLayout.cs`): a
   `VirtualizingPanelLayout` that lays out an `ItemsWrapGrid`'s properties in rows (or columns) of equal cells, with
   rules ported from microsoft-ui-xaml's `WrappingLayoutStrategyImpl` (MIT). Uno's own `ItemsWrapGrid` is unchanged
   (still an empty panel): WineExplorer's XamlShim uses this layout for its GridView panel. It has to be inside
   Uno.UI because `CreateLine` takes Uno.Foundation's internal `IndexPath`.
   The ported rules are under microsoft-ui-xaml's MIT licence (`WrapGridLayout.cs` carries its notice); a release of
   this `Uno.UI.dll` carries that licence alongside Uno's.
4. `src/Uno.UI/AssemblyInfo.cs`: `InternalsVisibleTo("XamlShim")` (the XamlShim panel implements `IVirtualizingPanel`
   and creates `WrapGridLayout`), and `AssemblyMetadata("WineExplorerChanges", "wex/uno-ui-7.0.65")`, which marks the
   build as modified for crash reports and tools.
5. The focused index follows collection changes (`src/Uno.UI/UI/Xaml/Controls/Primitives/Selector.cs`), for every
   `Selector` (`ListView`, `GridView`, `ComboBox`, `ListBox`, `FlipView`).
   - Before: inserting or removing items before the focused item, or moving items, left the selector's focused index
     where it was, so the next container prepared for that index (scrolling back, `ScrollIntoView`) took the focus
     from the item that had it.
   - Now the focused index moves as in WinUI's `Selector` (`Selector_Partial.cpp`, `OnItemsChanged`): an insertion
     at or before it moves it up, a removal before it moves it down, and the last focused index then equals it. With
     nothing focused, an insertion leaves the last focused index and a removal sets it to 0 once it is past the end,
     unless the list is now empty.
     The removal of the focused item itself leaves the index as it is.
   - A move of one item takes the focused index along (the moved item's new index, or one up or down for the items
     between). This is Uno's own rule, unverified on Windows: WinUI turns a move into a reset unless move
     notifications are on.
   - The arrow keys (`ListViewBase.TryMoveKeyboardFocusAndSelection`) start from the focused container's current
     index. Before, they started from the index stored when the container got the focus
     (`FocusedIndexContainerItem`), which collection changes do not update: after an insertion above the focused
     row, Down stayed on that row (Windows 10 g13, U1 tbr1058 and tbr1059) and, by the code, Up skipped one (no run).
   - Not WinUI's rules (code review 2026-12-21, not measured): a removal of several items that contains the focused
     one leaves the index (WinUI ends at the removal's start, capped at the last item); removing the focused last
     item leaves the index one past the end until the next focus change; a reset leaves the index (WinUI sets -1).
6. The focus leaves a removed item's container (`src/Uno.UI/UI/Xaml/Controls/ListViewBase/ListViewBase.cs`).
   - Before: the container of a removed item that had the focus (or held it in a child) was cleaned up with the
     focus, and three parts of Uno moved it: `Control.OnUnloaded` to the next focusable element, the new container's
     `PrepareContainerForItemOverride` to the item at the index, and the Skia accessibility layer's `RecoverFocus`
     (`Uno.UI.Runtime.dll`) to the removed container's next sibling, which the focus ended on.
   - Now, before the container is cleaned up, the focus moves to the container of the item now at that index (the
     last item when the removed one was last), keeping its focus state: one `LostFocus` and one `GotFocus`, as on
     Windows. `RecoverFocus` acts only on a focused element, so it has nothing to do. When the item now at that
     index has no container, or no item is left, Uno's behaviour is unchanged.
   - Uno raises `LostFocus` later, from the dispatcher, on the element that lost the focus. The removed container
     that held it stays a child of the panel (`VirtualizingPanelGenerator`), collapsed and without an item, until
     that has run, and out of the recycling cache (the next layout would reuse it for another item), so the event
     reaches the list as on Windows ("a container without an item"); then it is taken out and recycled. That step is
     queued at the dispatcher's normal priority, which runs first in, first out: the focus change queued its
     `LostFocus` items before it, so they run first, and steady normal-priority work cannot hold it back as it could
     at low priority. The mark that defers it is consumed by the container's first recycle or reuse, and a container
     that still has the focus is not deferred; index repair leaves a deferred container alone.
   - With keyboard focus, the list's vertical scroller moves in the removal's turn as WinUI's does (microsoft-ui-xaml,
     MIT: `Selector_Partial.cpp` `OnItemsChanged` and `SetFocusedItem`, `ModernCollectionBasePanel_ViewportManagement_Partial.cpp`
     `BeginTrackingFirstVisibleElement`; BXAML-39): the new container is brought into view with the focus padding of
     item 7 at the slot it has before the layout, then the offset moves back by the removed row's height when that
     row began above the view (the panel keeps the first visible element in place). Windows 10 19045: row 2 deleted
     at 100 px gives 60, row 11 (the last whole row) at 0 gives 40, row 14 at 100 or 120 gives 160. Only for one item
     removed, a list that is not grouped, and an items panel that stacks one item per row vertically
     (`ItemsStackPanel`, `StackPanel`; not `VirtualizingStackPanel`, whose `Orientation` Uno does not implement on
     Skia): in a wrapping panel the following items reflow, several removed items move WinUI's tracking by all of
     them, and removing a group's last item can take its header too (none recorded).
   - In the other cases, and when those slots are not known (no vertical scroller, containers not arranged), the new container is brought into
     view once the panel has laid the items out again, and only while it is at an item's slot: not when it is the
     held container of item 1 or has no item (as WinUI skips a container in its panel's garbage section).
7. Focus padding (`src/Uno.UI/UI/Xaml/Internal/InputManager.cs`), ported from microsoft-ui-xaml (MIT),
   `BringIntoViewHandler.cpp`.
   - Before: an element that got the keyboard focus was brought into view exactly at its bounds.
   - Now, as WinUI's `CBringIntoViewHandler::GetFocusedElementBoundingRectForPadding`: on each side the larger of
     20 px and the part of the focus visual outside the element, where the element and that padding still fit in
     the innermost scroller that scrolls in that direction. The visible-bounds adjustment (overscan, input pane) is
     left out. WinUI pads in physical pixels; this pads in the element's own units, so a scale transform between
     the element and its scroller mixes the two.
   - Pointer and programmatic focus get no padding (they do not bring the element into view), as in WinUI.
   - A list's arrow keys (`ListViewBase`) align the row with the viewport edge, then the focus change adds the
     padding, as Windows 10 does: Down from row 0 scrolls the list to 40 px and about 30 ms later to 20 px (BXAML-33,
     probe 1.0.77.0 with every offset timed). An earlier version moved the focus without the padding, from a
     recording read before the second scroll. The padding is applied after the next layout; a row that had no
     container when the key came (the selection change's scroll realizes it) is looked up again, and one that is not
     loaded yet is padded on its `Loaded`, because `StartBringIntoView` drops a request from an element that is not
     loaded (Wine, 1.0.80.0: 40 px, then 20 px 16 ms later).
8. `ScrollViewer.BringIntoViewOnFocusChange` (`src/Uno.UI/UI/Xaml/Controls/ScrollContentPresenter/ScrollContentPresenter.mux.cs`),
   ported from microsoft-ui-xaml (MIT), `ScrollViewer_Partial.cpp` (`ScrollViewer::OnBringIntoViewRequested`).
   - Before: the property was stored but nothing read it; a ScrollViewer brought every request into view.
   - Now, as in WinUI: a ScrollViewer whose `BringIntoViewOnFocusChange` is false does not scroll for a bring-into-view
     request inside it unless the request is forced into view, and marks the request handled, so no outer scroller
     acts on it either. That covers keyboard focus and an application's `StartBringIntoView`. A list's arrow keys still
     scroll the new row to the viewport edge (forced): in WinUI they end in `Selector::ScrollIntoView`, a panel scroll
     that does not read the property, which gates only their focus padding.
   - Forced, as in WinUI: the text caret (`TextBox`, `RichEditBox`), a `TextBox` getting the focus unless its own
     `ScrollViewer.BringIntoViewOnFocusChange` is false, `ComboBox` items, list and grid item automation peers'
     `ScrollIntoView`, the scroll-item automation adapter, text-range automation, the focused element above the soft
     keyboard (`InputPane`), `Selector`'s `ScrollIntoView` for other selectors (a direct API), and
     `ScrollContentPresenter.MakeVisible` (a direct call). The flag is internal
     (`BringIntoViewRequestedEventArgs.ForceIntoView`, `UIElement.StartBringIntoView(options, bool)`).
   - The Pivot's scroller ignores requests altogether, as WinUI's (`IsRequestBringIntoViewIgnored`, set by the Pivot on
     its template's `ScrollViewer`): it neither scrolls nor handles them, so a page scroller around the Pivot brings
     the focused element into view (BXAML-44; before, its `BringIntoViewOnFocusChange` false dropped the request).
   - Uno's own templates that set the property false now behave as WinUI's do: the `TextBox` of the
     `AutoSuggestBox` template (the property is on the box, so it gets the focus without an outer request being
     forced), and a scroll-bar-less `ScrollViewerStyle` (`CalendarView` scrolls itself, so it is unaffected).
     WinUI's skip while the user manipulates the scroller (`IsInManipulation`) is not ported.
9. Tab and lists (`src/Uno.UI/UI/Xaml/Controls/ListViewBase/ListViewBase.cs`, `Primitives/Selector.cs`,
   `src/Uno.UI/UI/Xaml/Input/FocusManager.mux.cs`), from microsoft-ui-xaml (MIT), `ListViewBase_Partial.cpp`, and
   Windows 10 recordings (BXAML-33, BXAML-40).
   - Tab or Shift+Tab into a list whose item has had the focus enters on that item (its last focused index), as WinUI's
     `ListViewBase::GetFirstFocusableElementOverride` and `TryNextElementType` do. Before, Uno entered on the first
     item. A list that never had an item focused is searched as before. A last focused row without a container (out of
     view) is not scrolled to, unlike WinUI: Uno's search then enters on the first item.
   - Tab past the last tab stop (or Shift+Tab past the first) takes the focus out of the content and brings it back
     from the window on the next dispatcher turn, on the first (last) tab stop as entered from outside, as a Windows 10
     CoreWindow application does: nothing is focused when the key's handling returns, then `LostFocus` and `GotFocus`,
     also of the same element when it is the only tab stop. Before, Uno cycled at the root at once and, onto the element
     already focused, raised nothing. Only where the host turns it on (`FocusManager.TabLeavesContent`, internal, off
     by default): XamlShim sets it for a CoreWindow application's window, not for a `DesktopWindowXamlSource`, whose Tab
     goes out of the island as before. On Skia every window's content root is an island root, so the type of the
     content root cannot tell the two apart. Never for a query; the re-entry runs on the content's dispatcher.
10. A hidden `ContentDialog` gives the focus back (`src/Uno.UI/UI/Xaml/Controls/ContentDialog/ContentDialog.cs`), from
    microsoft-ui-xaml (MIT), `ContentDialog_Partial.cpp`, and Windows 10 recordings (BXAML-57).
    - The element focused when the dialog first sets its own focus is kept (a weak reference, once per show, reset by
      `ShowAsync`), as WinUI's `SetInitialFocusElement`, and focused again (`FocusState.Programmatic`, as WinUI) when
      the dialog hides, before its popup is closed: the dialog's controls then unload with the focus already outside
      the dialog. Windows 10 moves the focus from the dialog's text box back to the page's in one change.
    - Once per show is on purpose, unlike WinUI, whose `SetInitialFocusElement` saves the focused element at each call:
      Uno calls `SetDialogFocus` twice per show (`Popup.Opened`, then the popup panel becoming visible), and a save at
      the second call would keep the dialog's own focused control. Do not make it save at each call when syncing.
11. The focus leaving a closing popup (`src/Uno.UI/UI/Xaml/Controls/Popup/PopupRoot.cs`,
    `src/Uno.UI/UI/Xaml/Input/FocusManager.mux.cs`), from microsoft-ui-xaml (MIT), `focusmgr.cpp`, `uielement.cpp`,
    and Windows 10 recordings (BXAML-56).
    - While `PopupRoot` removes a closing popup's panel, the focus manager holds it (`FocusManager.LeavingSubtree`,
      internal) and `SetFocusOnNextFocusableElement` takes neither its next element nor its first-element fallback
      from that panel. WinUI deactivates a leaving subtree before each focused control's `LeaveImpl` moves the focus
      on (`CUIElement::IsFocusable` needs `IsActive`); Uno unloads one control at a time, so the popup's other controls
      were still candidates. Windows 10 moves the focus from a closing dialog's text box to the page's first control in
      one change, past every control of the dialog; before, Uno went through the dialog's other controls and its
      `PrimaryButton`.
    - The popup's child is held too (`FocusManager.LeavingChild`): as the panel's children unload, the child's parent is
      already cleared, so a walk up from one of its controls stops at the child, short of the panel.
    - Not covered: the walk uses `VisualTreeHelper.GetParent`, so a candidate that is not a `UIElement` (a `Hyperlink`
      or another text element in the popup's content) is not recognized as inside the popup and can still take the focus.
      A first-element fallback inside the popup is dropped without a further search; with a focusable control in the page
      behind the popup this does not happen (the page's control comes first), and with none the focus is cleared, as for
      a page with nothing focusable.
12. The focus after a light-dismiss or flyout popup closes (`src/Uno.UI/UI/Xaml/Controls/Popup/Popup.Base.cs`,
    `Popup.WithPopupRoot.cs`, `Popup.h.mux.cs`, `PopupRoot.mux.cs`, `src/Uno.UI/UI/Xaml/Input/FocusManager.mux.cs`), from
    microsoft-ui-xaml (MIT), `popup.cpp` (`CPopup::Close`), and Windows 10 recordings (BXAML-58).
    - After the popup's panel is removed, if the popup itself, an element of its child, or nothing has the focus, the
      focus goes to the element focused when the popup opened, else to the first focusable element from the root
      (`GetFirstFocusableElementFromRoot`, now internal), else it is cleared. Before, Uno only focused the saved element,
      before the panel was removed, and only for `IsLightDismissEnabled`; a flyout shown with nothing focused kept the
      focus on its closed `Popup`. Windows 10 moves it from the `Popup` to the page's first button in one change.
    - The focus state is the one `PopupRoot.CloseTopmostPopup` asks for (`m_focusStateAfterClosing`, the Uno Todo there:
      Keyboard for Escape), else the one saved at opening, else Programmatic, as WinUI. Windows 10 reports `Keyboard`
      after Escape.
    - Not ported: WinUI's `isForLightDismiss` flag on the focus movement (Uno's `FocusMovement` has none).
    - While such a popup's panel is removed, the focus leaving one of its controls goes to the `Popup` itself
      (`FocusManager.LeavingPopup`, internal, set by `PopupRoot` with `LeavingSubtree`; the popup stays focusable until
      the restore has run), then the restore moves it on. Windows 10 goes from a control in the flyout to its `Popup`
      and on to the element focused before it opened (Escape, a click outside, `Hide`), and from an invoked menu item
      to its `Popup` and on to the first control. Without this the BXAML-56 path moved the focus straight to the
      page's first control, before the restore could run.
    - Not covered: a flyout's popup without light dismiss (`IsLightDismissEnabled` false, so `m_fIsLightDismiss` is
      false) is not focusable and gets no `Popup` step: the focus leaving its control goes the BXAML-56 way, to the
      page's first control, and the restore does not run because the focus is already on a page control. 0.3.27 did
      not restore for such a popup either.
13. Group headers in the managed list layout (`src/Uno.UI/UI/Xaml/Controls/ListViewBase/VirtualizingPanelLayout.managed.cs`,
    new `VirtualizingPanelLayout.GroupHeaders.managed.cs`, `ItemsStackPanel/ItemsStackPanelLayout.managed.cs`,
    `ListViewBase.managed.cs`). Uno's managed layout walked a grouped source group by group but made no header (Uno
    issue 21019); its native layouts, which did, are gone.
    - A list with a `GroupStyle` and a grouped source shows a header before the first item of each group: the
      container of `GetGroupHeaderContainer` (`ListViewHeaderItem`), with `GroupStyle.HeaderContainerStyle`, the
      template from `HeaderTemplate` or `HeaderTemplateSelector`, and the group (`ICollectionViewGroup.Group`) as
      content and data context.
    - A header belongs to the line of its group's first item and lies before it, so a line starts at its first header.
      The header of an empty group that is shown goes with the next group that has items, or after the last item.
    - Headers are kept over a light rebuild, pooled when their line leaves, and counted in the estimated extent.
    - `ListViewBase.ContainerFromGroupIndex` returns the materialized header (was `NotImplementedException`).
    - Only for one item per line (`ItemsStackPanel`); the wrap grid has no sections yet.
    - Sticky headers (`AreStickyGroupHeadersEnabled`): the header of the group at the viewport's start stays there,
      over the items, until the next group's header pushes it out; it is kept outside the lines when its own line is
      gone. The items under it are clipped at its end (its background is transparent). `ScrollIntoView` leaves room
      for it.
    - `ItemsStackPanel.FirstVisibleIndex` and `LastVisibleIndex` are the items in view, not under the sticky header
      (were the first and last with a container, the buffered ones included).
    - The arrow keys stop at each header, that of an empty group too; the selection stays. A header with the focus (or
      with the focused control in it) is kept when its line scrolls away. A header that has no container yet
      (`CacheLength` 0, at the viewport's end) is passed over.
    - A jump or a `ScrollIntoView` in a grouped list starts from the item's group (was a row of the first group).
    - Not done: the headers of a
      source of empty groups only, `GroupHeaderPlacement`, `GroupPadding`,
      `GroupHeaderContainerFromItemContainer`.
14. What changes while a window is minimized is drawn when it comes back
    (`src/Uno.UI/UI/Xaml/Media/CompositionTarget.Rendering.cs`). A minimized window has no size: a frame recorded then
    had its changed regions clamped to nothing and was not presented, and after the restore the size was the one
    presented last, so only later changes were drawn. A frame whose size differs from the one recorded before makes
    the next present repaint everything; so does a frame dropped with damage that was not presented, and a present that
    threw. A frame recorded without a size is never presented.
15. A tooltip that the application opens itself (`IsOpen`) is placed at its target, without a default offset
    (`src/Uno.UI/UI/Xaml/Controls/ToolTip/ToolTip.cs`). The input mode started as Mouse and was never reset, so such a
    tooltip went to the last place of the pointer, or to the window's corner. It is None now until `ToolTipService` or
    `Slider` sets it, and None again once closed, as in WinUI's `ToolTip_Partial.cpp`. `ToolTipService` no longer
    writes over the tooltip's own `Placement` (`ToolTipService.cs`): a `ToolTipService.Placement` on the element goes
    before it while the tooltip is open, as in WinUI.
16. A new `AcrylicBrush` has Windows' values: `TintColor` #CCFFFFFF, `TintOpacity` 1, `FallbackColor` #00FFFFFF
    (`src/Uno.UI/UI/Xaml/Media/AcrylicBrush/AcrylicBrush.cs`, `src/Uno.UI/UI/Xaml/Media/XamlCompositionBrushBase.cs`;
    were #00000000, 0.5 and #00000000). Measured on Windows 10 (19045); the fallback is that of every
    `XamlCompositionBrushBase`, as in WinUI's `XamlCompositionBrush.h`.
17. `AcrylicBrush.AlwaysUseFallback` works (it was read nowhere), a new `FallbackColor` or `BackgroundSource` shows, and
    a brush with `BackgroundSource` HostBackdrop shows its fallback color while the window is inactive, as measured on
    Windows 11 (26300) (`src/Uno.UI/UI/Xaml/Media/AcrylicBrush/AcrylicBrush.cs`). XamlShim reports the activation. Not
    done: HostBackdrop still blurs the application's own content, the change has no transition, and the fallback ignores
    the brush's `Opacity`.
18. A flyout or menu opens 4 px from its target (`src/Uno.UI/UI/Xaml/Controls/Flyout/FlyoutPopupPanel.cs`; was 5), as
    measured on Windows 10 (19045).
19. A `NavigationView` at the top of the window keeps clear of the title bar its application draws into
    (`src/Uno.UI/UI/Xaml/Controls/NavigationView/NavigationView.cs`, `HostTitleBar.cs`): the host gives the height and
    visibility, which Uno's `CoreApplicationViewTitleBar` does not have.
20. `Control.GetTemplateChild` finds an object of the template that has an `x:Name` but no `Name` property, such as a brush,
    in a template read at run time (`src/Uno.UI/UI/Xaml/Markup/Reader/XamlObjectBuilder.cs`, `TemplateNames.cs`,
    `src/Uno.UI/UI/Xaml/Controls/Control/Control.cs`). The reader dropped such a name.
21. A key frame animation that the host reports as started on a visual without a window ends on time, so that
    `CompositionScopedBatch.Completed` comes, and it runs once the visual is in a window
    (`src/Uno.UI/UI/Xaml/Media/WaitingAnimations.cs`, `CompositionTarget.Rendering.cs`). Uno's compositor
    (`Uno.UI.Composition`, not changed) counts it in the batch and never runs it.
    One animation started on several visuals is kept once with all of them, and does not run twice.
22. A list element with its items inside a template (`<PathFigureCollection><PathFigure/></PathFigureCollection>`) passes
    the check of a template read at run time (`src/Uno.UI/UI/Xaml/Markup/Reader/XamlObjectBuilder.cs`). The reader
    itself accepted it, but the check failed the whole template.
23. The text of a `RichTextBlock` is aligned in the width it was arranged in, as its embedded elements are
    (`src/Uno.UI/UI/Xaml/Documents/ParsedText.cs`, `BlockLayout/ParagraphNode.cs`). It was aligned in the width it was
    measured with, so right-aligned or centred text and its embedded elements were drawn apart.
24. A visual state whose trigger is active already while the control's template is read gets its setters applied once the
    template is loaded (`src/Uno.UI/UI/Xaml/FrameworkElement.Layout.cs`). The elements the setters name did not exist
    before, and the state was not applied again because it was the current one.
25. `Control.GetTemplateChild` finds visual states, their groups and the items of submenus
    (`src/Uno.UI/UI/Xaml/Markup/Reader/TemplateNames.cs`, `XamlObjectBuilder.cs`), as on Windows.
26. A setter or an animation of a visual state whose target is not in the tree asks the host for an element it holds back
    (`src/Uno.UI/UI/Xaml/HeldBackElements.cs`, `Setter.cs`, `Media/Animation/Timeline.cs`): on Windows, naming an element with
    `x:Load="False"` there creates it.
27. `SemanticZoom` with the views' part in `ListViewBase` (`src/Uno.UI/UI/Xaml/Controls/SemanticZoom`, `ListViewBase`, `ScrollViewer`): taken
    over from upstream (pull request 27609, a port of WinUI 2.7.2), with its two corrections of `CollectionView.IndexOf` and of
    an attached `ZoomMode`. It was an empty stub.
28. A `Duration` that has a time span is converted for a property of type `TimeSpan` (`src/Uno.UI/DataBinding/BindingPropertyHelper.cs`): the
    toolkit's animations take a `<Duration>` resource so.
29. `EffectiveViewportChangedEventArgs` has `BringIntoViewDistanceX`, `BringIntoViewDistanceY` and `MaxViewport`
    (`src/Uno.UI/UI/Xaml/EffectiveViewportChangedEventArgs.cs`), computed when they are read, after microsoft-ui-xaml's
    `UIElementLayout.cpp`. They threw, which ended the handler of a picture that loads when it comes near.
30. `MediaTransportControls` stay while a medium without a picture plays (`MediaTransportControls.cs`, WinUI's `m_isAudioOnly`).
31. `MediaTransportControls` show their times in a `ContentControl`, too, in the format of WinUI's `ConvertSecondsToHString`
    (`MediaTransportControls.MediaPlayer.cs`).
32. `MediaTransportControls` go to the state `Error` and set `ErrorTextBlock` when a medium cannot be opened
    (`MediaTransportControls.cs`, `MediaTransportControls.MediaPlayer.cs`, the English texts in `WinUIResources/en-us`), after
    microsoft-ui-xaml's `MediaTransportControlsMPE_Partial.cpp`. They stayed in `Loading`.
33. Setters and animations of visual states find the items of menus and submenus in a template (`Markup/Reader/TemplateNames.cs`,
    `Setter.cs`, `Media/Animation/Timeline.cs`), and objects without a `Name` property: a template is one name scope. `FindName`
    does not look into submenus, so such a setter did nothing.
34. The focus frame is hidden until an element has the focus by the keyboard (`Controls/FocusVisual/SystemFocusVisual.cs`).
35. `CompositionVisualSurface` draws its source without the source's own opacity and visibility and those of its ancestors, and with the opacity
    of the sprite that shows it (`src/Uno.UI.Composition/Composition/Visual.skia.cs`, `CompositionVisualSurface.skia.cs`), as measured on
    Windows 10 22H2. The toolkit's `OpacityMaskView` hides its content so and shows the picture: nothing was seen. The walk for it leaves the state of
    the frame alone; a source that contains its own picture is drawn once in it and no longer ends the program.
36. `CompositionMaskBrush` counts the opacity once (`CompositionMaskBrush.skia.cs`), not in the source and in the mask, and its two layers are as large as
    its area, not as the window.
37. `CompositionObject.PropagateChanged` goes on when a listener made the list of listeners shorter (`CompositionObject.Context.cs`).
38. The XAML reader makes the entries of a theme dictionary for that theme (`src/Uno.UI/UI/Xaml/Markup/Reader/XamlObjectBuilder.cs`; "Default" is
    the theme that has none of its own beside it): a
    `{StaticResource}` in them that names a resource of another dictionary was looked up for the theme that was active, so the default text colour
    of the Microsoft Store was black in its dark parts.
