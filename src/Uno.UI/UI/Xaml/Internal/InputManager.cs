// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.
// InputManager.h, InputManager.cpp, BringIntoViewHandler.cpp (the focus padding)
// Modified by WineExplorer on branch wex/uno-ui-7.0.65 (Uno 7.0.65, commit 30034eef): an element that gets the
// keyboard focus is brought into view with WinUI's padding. Changed lines are marked WINEEXPLORER CHANGE; see
// WINEEXPLORER-CHANGES.md.

#nullable enable

using System;
using DirectUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Uno.UI.Xaml.Input;
using Uno.UI.Xaml.Internal;
using Windows.Devices.Input;
using Windows.UI.Input.Preview.Injection;

namespace Uno.UI.Xaml.Core;

internal partial class InputManager : IInputInjectorTarget
{
	private readonly ContextMenuProcessor _contextMenuProcessor;

	public InputManager(ContentRoot contentRoot)
	{
		_contextMenuProcessor = new ContextMenuProcessor(contentRoot);

		ContentRoot = contentRoot;

		ConstructKeyboardManager();

		ConstructPointerManager();

#if HAS_INPUT_INJECTOR
		InputInjector.SetTargetForCurrentThread(this);
#endif
	}

	internal ContextMenuProcessor ContextMenuProcessor => _contextMenuProcessor;

	partial void ConstructKeyboardManager();

	partial void ConstructPointerManager();

	/// <summary>
	/// Initialize the InputManager.
	/// </summary>
	internal void Initialize(object host)
	{
		InitializeKeyboard(host);
		InitializePointers(host);
		InitDragAndDrop();
		Initialized = true;
	}

	partial void InitializeKeyboard(object host);

	internal ContentRoot ContentRoot { get; }

	internal bool Initialized { get; private set; }

	//TODO Uno: Set along with user input - this needs to be adjusted soon
	// InputDeviceCache::Init: start with a good default for Xbox, will re-establish this when first user input comes in
	internal InputDeviceType LastInputDeviceType { get; set; } = XboxUtility.IsOnXbox() ? InputDeviceType.GamepadOrRemote : InputDeviceType.None;

	internal FocusInputDeviceKind LastFocusInputDeviceKind =>
		LastInputDeviceType switch
		{
			InputDeviceType.None => FocusInputDeviceKind.None,
			InputDeviceType.Mouse => FocusInputDeviceKind.Mouse,
			InputDeviceType.Touch => FocusInputDeviceKind.Touch,
			InputDeviceType.Pen => FocusInputDeviceKind.Pen,
			InputDeviceType.Keyboard => FocusInputDeviceKind.Keyboard,
			InputDeviceType.GamepadOrRemote => FocusInputDeviceKind.GameController,
			_ => throw new ArgumentOutOfRangeException()
		};

	internal bool ShouldRequestFocusSound()
	{
		//TODO Uno: Implement
		return false;
	}

	internal void NotifyFocusChanged(DependencyObject focusedElement, bool bringIntoView, bool animateIfBringIntoView)
	{
		//TODO Uno: match WinUI
		// WINEEXPLORER CHANGE (BXAML-34, review S2): a caller that brings the element into view itself, later
		if (bringIntoView && !SuppressFocusBringIntoView)
		{
			// A Hyperlink is focusable without being a UIElement, so fall back to the element containing it.
			var target = focusedElement as UIElement
				?? FocusableHelper.GetContainingFrameworkElementIfFocusable(focusedElement);

			if (target is null)
			{
				return;
			}

			// WINEEXPLORER CHANGE: WinUI's padding around the focused element (BXAML-33)
			var options = new BringIntoViewOptions
			{
				AnimationDesired = animateIfBringIntoView
			};
			if (!SuppressFocusPadding)
			{
				options.TargetRect = GetFocusBringIntoViewRect(target);
			}

			target.StartBringIntoView(options);
		}
	}

	// WINEEXPLORER CHANGE (BXAML-33, BXAML-34): WinUI's ExtraPixelsForBringIntoView (BringIntoViewHandler.cpp).
	private const double ExtraPixelsForBringIntoView = 20;

	/// <summary>
	/// WINEEXPLORER CHANGE: set while a caller that has already brought the element into view moves the focus to it,
	/// so the focus change does not scroll again (a list's arrow keys: Windows 10 aligns the row with the viewport
	/// edge, without padding).
	/// </summary>
	[ThreadStatic]
	internal static bool SuppressFocusPadding;

	/// <summary>
	/// WINEEXPLORER CHANGE (BXAML-34, review S2): set while a caller moves the focus to an element that the layout has
	/// not placed yet and brings it into view itself once it has (a list whose focused item was removed).
	/// </summary>
	[ThreadStatic]
	internal static bool SuppressFocusBringIntoView;

	/// <summary>
	/// WINEEXPLORER CHANGE: the rectangle, in the element's coordinates, that a keyboard focus change brings into
	/// view, as WinUI's CBringIntoViewHandler::GetFocusedElementBoundingRectForPadding computes it: on each side the
	/// larger of 20 px and the part of the focus visual outside the element, added only where the element and that
	/// padding still fit in the innermost scroller that scrolls in that direction. The visible-bounds adjustment
	/// (overscan, input pane) is left out. Ported from microsoft-ui-xaml (MIT), BringIntoViewHandler.cpp. WinUI pads in
	/// physical pixels and compares global sizes; this pads in the element's own units and compares them with the
	/// scrollers' viewports, so a scale transform between them mixes the two.
	/// </summary>
	internal static Rect GetFocusBringIntoViewRect(UIElement element)
	{
		var width = element.RenderSize.Width;
		var height = element.RenderSize.Height;
		if (width <= 0 || height <= 0)
		{
			return new Rect(0, 0, width, height);
		}

		GetInnermostScrollableViewport(element, out var viewportWidth, out var viewportHeight);
		var margin = (element as FrameworkElement)?.FocusVisualMargin ?? default;

		double Padding(double visualMargin, double size, double viewport)
			=> Math.Max(Math.Min(visualMargin < 0 ? -visualMargin : 0, viewport - size), ExtraPixelsForBringIntoView);

		double x = 0, y = 0;
		var left = Padding(margin.Left, width, viewportWidth);
		if (width + left < viewportWidth)
		{
			x -= left;
			width += left;
		}

		var top = Padding(margin.Top, height, viewportHeight);
		if (height + top < viewportHeight)
		{
			y -= top;
			height += top;
		}

		var right = Padding(margin.Right, width, viewportWidth);
		if (width + right < viewportWidth)
		{
			width += right;
		}

		var bottom = Padding(margin.Bottom, height, viewportHeight);
		if (height + bottom < viewportHeight)
		{
			height += bottom;
		}

		return new Rect(x, y, width, height);
	}

	// WINEEXPLORER CHANGE: the viewport sizes of the innermost ScrollViewers that can scroll horizontally and
	// vertically (WinUI's GetInnermostScrollableScrollerWidthAndHeight); 0 where none can.
	private static void GetInnermostScrollableViewport(UIElement element, out double width, out double height)
	{
		width = 0;
		height = 0;
		bool horizontalFound = false, verticalFound = false;
		for (var current = VisualTreeHelper.GetParent(element); current is not null && !(horizontalFound && verticalFound); current = VisualTreeHelper.GetParent(current))
		{
			if (current is not ScrollViewer scrollViewer)
			{
				continue;
			}

			if (!horizontalFound && scrollViewer.HorizontalScrollMode != ScrollMode.Disabled && scrollViewer.ScrollableWidth > 0)
			{
				horizontalFound = true;
				width = scrollViewer.ViewportWidth;
			}

			if (!verticalFound && scrollViewer.VerticalScrollMode != ScrollMode.Disabled && scrollViewer.ScrollableHeight > 0)
			{
				verticalFound = true;
				height = scrollViewer.ViewportHeight;
			}
		}
	}

	internal bool LastInputWasNonFocusNavigationKeyFromSIP()
	{
		//TODO Uno: Implement
		return false;
	}
}
