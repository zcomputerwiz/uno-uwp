// Modified by WineExplorer contributors, 2026 (Apache License 2.0, section 4(b)); see WINEEXPLORER-CHANGES.md.
using System;
using DirectUI;
using Uno.UI;
using Uno.UI.DataBinding;
using Uno.UI.Helpers.Boxes;
using Uno.UI.Xaml.Controls;
using Uno.UI.Xaml.Core;
using Uno.UI.Xaml.Input;
using Windows.Foundation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinUICoreServices = Uno.UI.Xaml.Core.CoreServices;

namespace Microsoft.UI.Xaml.Controls.Primitives;

public partial class Popup : FrameworkElement, IPopup, IBackButtonListener
{
	private ManagedWeakReference _lastFocusedElement;
	private FocusState _lastFocusState = FocusState.Unfocused;
	private IDisposable _openPopupRegistration;

	public event EventHandler<object> Closed;
	public event EventHandler<object> Opened;

	/// <summary>
	/// Defines a custom layouter which overrides the default placement logic of the <see cref="PopupPanel"/>
	/// </summary>
	internal IDynamicPopupLayouter CustomLayouter { get; set; }

	/// <summary>
	/// Controls whether the Popup should propagate its own DataContext to its Child.
	///
	/// This is particularly useful when the child is a direct dependency of an entered UIElement
	/// while the popup is not (e.g. ToolTip created through ToolTipService)
	/// </summary>
	internal bool PropagatesDataContextToChild { get; set; } = true;

	internal override void OnPropertyChanged2(DependencyPropertyChangedEventArgs args)
	{
		if (args.Property == AllowFocusOnInteractionProperty ||
			args.Property == AllowFocusWhenDisabledProperty)
		{
			PropagateFocusProperties();
		}

		base.OnPropertyChanged2(args);
	}

	private protected override void OnUnloaded()
	{
		IsOpen = false;
		OnUnloadedPartial();
		base.OnUnloaded();
	}

	partial void OnUnloadedPartial();

	/// <inheritdoc />
	protected override Size MeasureOverride(Size availableSize)
	{
		// As the Child is NOT part of the visual tree, it does not have to be measured
		return new Size(Width, Height).FiniteOrDefault(default);
	}

	/// <inheritdoc />
	protected override Size ArrangeOverride(Size finalSize)
	{
		// As the Child is NOT part of the visual tree, it does not have to be arranged,
		// but we need to manually propagate Translation
		PopupPanel.Translation = Translation;
		return finalSize;
	}

	partial void OnIsOpenChangedPartial(bool oldIsOpen, bool newIsOpen)
	{
		if (newIsOpen)
		{
			//set up back button support if necessary
			if (DXamlCore.Current.BackButtonSupported && ShouldDismiss(DismissalTriggerFlags.BackPress))
			{
				BackButtonIntegration.RegisterListener(this);
			}

			var xamlRoot = XamlRoot ?? Child?.XamlRoot ?? WinUICoreServices.Instance.ContentRootCoordinator.Unsafe_IslandsIncompatible_CoreWindowContentRoot?.XamlRoot;

			if (xamlRoot != XamlRoot)
			{
				XamlRoot = xamlRoot;
			}

			if (xamlRoot is not null)
			{
				_openPopupRegistration = xamlRoot.VisualTree.PopupRoot.RegisterOpenPopup(this);
			}

			if (IsLightDismissEnabled || AssociatedFlyout is { })
			{
				if (IsLightDismissEnabled)
				{
					m_fIsLightDismiss = true;
				}

				// Store last focused element
				var focusManager = VisualTree.GetFocusManagerForElement(this);
				var focusedElement = focusManager?.FocusedElement as UIElement;
				var focusState = focusManager?.GetRealFocusStateForFocusedElement() ?? FocusState.Unfocused;
				if (focusedElement != null && focusState != FocusState.Unfocused)
				{
					_lastFocusedElement = WeakReferencePool.RentWeakReference(this, focusedElement);
					_lastFocusState = focusState;
				}

				// Usually, FrameworkElements handle focus management inside OnLoaded/OnUnloaded,
				// but since popups are (un)loaded, we have to do it here.
				if (m_shouldTakeFocus && Child is FrameworkElement fw && fw.AllowFocusOnInteraction)
				{
					// Give the child focus if allowed
					Focus(FocusState.Programmatic);
				}
			}
		}
		else
		{
			_openPopupRegistration?.Dispose();

			BackButtonIntegration.UnregisterListener(this);

			// WineExplorer (BXAML-58): as in WinUI's CPopup::Close, the focus is moved after the child has left the
			// popup root (RestoreFocusAfterClose, called from OnIsOpenChangedPartialNative), for a light-dismiss
			// popup or a flyout's popup.
			_restoreFocusAfterClose = m_fIsLightDismiss || IsLightDismissEnabled || IsFlyout;

			// While the restore is pending the popup stays focusable (IsFocusable needs m_fIsLightDismiss): the focus
			// leaving its child's controls goes to the popup itself (FocusManager.LeavingPopup), as on Windows 10, and
			// RestoreFocusAfterClose clears the flag.
			if (!_restoreFocusAfterClose)
			{
				m_fIsLightDismiss = false;
			}
		}
	}

	private bool _restoreFocusAfterClose;

	/// <summary>WineExplorer (BXAML-58): the popup is closing and RestoreFocusAfterClose will move the focus.</summary>
	internal bool RestoresFocusAfterClose => _restoreFocusAfterClose;

	/// <summary>
	/// WineExplorer (BXAML-58), ported from WinUI's CPopup::Close: if the closed popup still has the focus, or one of
	/// its child's elements has it, or nothing has it, the focus goes to the element that had it when the popup
	/// opened; failing that to the first focusable element from the root; failing that it is cleared. The focus
	/// state is the one the close asked for (Keyboard for Escape), else the one saved at opening, else Programmatic.
	/// </summary>
	private void RestoreFocusAfterClose()
	{
		var focusStateAfterClosing = m_focusStateAfterClosing;
		m_focusStateAfterClosing = FocusState.Unfocused;

		if (!_restoreFocusAfterClose)
		{
			return;
		}

		_restoreFocusAfterClose = false;
		m_fIsLightDismiss = false;

		var previous = _lastFocusedElement?.Target as DependencyObject;
		var savedFocusState = _lastFocusState;
		_lastFocusedElement = null;
		_lastFocusState = FocusState.Unfocused;

		var focusManager = VisualTree.GetFocusManagerForElement(this);
		if (focusManager is null)
		{
			return;
		}

		var focused = focusManager.FocusedElement;
		if (focused is not null && focused != this && !IsInChild(focused))
		{
			return;
		}

		var focusState = focusStateAfterClosing;
		if (focusState == FocusState.Unfocused)
		{
			focusState = savedFocusState == FocusState.Unfocused ? FocusState.Programmatic : savedFocusState;
		}

		var wasFocused = false;

		// #1. The element that had the focus when the popup opened.
		if (previous is not null && FocusProperties.IsFocusable(previous))
		{
			var previousState = focusState;
#if __SKIA__
			// Ported from: Popup.cpp Close: when the focus goes back to an element inside an opened text control
			// flyout, Keyboard rather than Pointer, to keep the selection highlight.
			if (previousState == FocusState.Pointer
				&& previous is UIElement previousElement
				&& Internal.TextControlFlyoutHelper.IsElementChildOfOpenedFlyout(previousElement))
			{
				previousState = FocusState.Keyboard;
			}
#endif
			wasFocused = focusManager.SetFocusedElement(new FocusMovement(previous, FocusNavigationDirection.None, previousState)).WasMoved;
		}

		// #2. The first focusable element from the root.
		if (!wasFocused && focusManager.GetFirstFocusableElementFromRoot(useReverseDirection: false) is { } first)
		{
			wasFocused = focusManager.SetFocusedElement(new FocusMovement(first, FocusNavigationDirection.None, focusState)).WasMoved;
		}

		// #3. Clear the focus, so the popup does not keep it.
		if (!wasFocused)
		{
			focusManager.ClearFocus();
		}
	}

	private bool IsInChild(DependencyObject element)
	{
		var child = Child;
		for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current) ?? (current as FrameworkElement)?.Parent)
		{
			if (current == child)
			{
				return true;
			}
		}

		return false;
	}

	partial void OnChildChangedPartial(UIElement oldChild, UIElement newChild)
	{
		if (oldChild is FrameworkElement oldChildFe && oldChildFe.LogicalParentOverride == this)
		{
			oldChildFe.SetLogicalParent(null);
		}
		if (newChild is FrameworkElement newChildFe)
		{
			newChildFe.SetLogicalParent(this);
		}

		if (oldChild is DependencyObject provider &&
			provider.DataContextPropertyInternal is { } providerDataContextProperty &&
			provider.ReadLocalValue(providerDataContextProperty) != DependencyProperty.UnsetValue)
		{
			provider.ClearValue(AllowFocusOnInteractionProperty, DependencyPropertyValuePrecedences.Local);
			provider.ClearValue(AllowFocusWhenDisabledProperty, DependencyPropertyValuePrecedences.Local);
		}

		UpdateDataContext(null);
		PropagateFocusProperties();
	}

	protected internal override void OnDataContextChanged(DependencyPropertyChangedEventArgs e)
	{
		base.OnDataContextChanged(e);

		UpdateDataContext(e);
	}

	private void UpdateDataContext(DependencyPropertyChangedEventArgs e)
	{
		if (PropagatesDataContextToChild)
		{
			var popupPanelStore = ((DependencyObject)PopupPanel);
			if (popupPanelStore.DataContextPropertyInternal is { } dataContextProperty)
			{
				popupPanelStore.SetValue(dataContextProperty, DataContext, DependencyPropertyValuePrecedences.Local);
			}
		}
	}

	private void PropagateFocusProperties()
	{
		if (Child is DependencyObject provider)
		{
			provider.SetValue(AllowFocusOnInteractionProperty, Boxer.Box(AllowFocusOnInteraction), DependencyPropertyValuePrecedences.Local);
			provider.SetValue(AllowFocusWhenDisabledProperty, Boxer.Box(AllowFocusWhenDisabled), DependencyPropertyValuePrecedences.Local);
		}
	}

	/// <summary>
	/// A layouter responsible to layout the content of a popup at the right place
	/// </summary>
	internal interface IDynamicPopupLayouter
	{
		/// <summary>
		/// Measure the content of the popup
		/// </summary>
		/// <param name="available">The available size to place to render the popup. This is expected to be the screen size.</param>
		/// <param name="visibleSize">The size of the visible bounds of the window. This is expected to be AtMost the available.</param>
		/// <returns>The desired size to render the content</returns>
		Size Measure(Size available, Size visibleSize);

		/// <summary>
		/// Render the content of the popup at its final location
		/// </summary>
		/// <param name="finalSize">The final size available to render the view. This is expected to be the screen size.</param>
		/// <param name="visibleBounds">The frame of the visible bounds of the window. This is expected to be AtMost the finalSize.</param>
		/// <param name="desiredSize">The size at which the content expect to be rendered. This is the result of the last <see cref="Measure"/>.</param>
		/// <param name="upperLeftOffset">Coordinate system adjustment, applied to the resulting frame computed from the popup content</param>
		void Arrange(Size finalSize, Rect visibleBounds, Size desiredSize);
	}

	partial void OnIsLightDismissEnabledChangedPartial(bool oldIsLightDismissEnabled, bool newIsLightDismissEnabled)
	{
		BackButtonIntegration.UnregisterListener(this);

		if (!IsOpen || !DXamlCore.Current.BackButtonSupported)
		{
			return;
		}

		if (ShouldDismiss(DismissalTriggerFlags.BackPress))
		{
			BackButtonIntegration.RegisterListener(this);
		}
	}

	event EventHandler<object> IPopup.Closed
	{
		add => Closed += value;
		remove => Closed -= value;
	}

	event EventHandler<object> IPopup.Opened
	{
		add => Opened += value;
		remove => Opened -= value;
	}

	bool IPopup.IsOpen
	{
		get => IsOpen;
		set => IsOpen = value;
	}

	UIElement IPopup.Child
	{
		get => Child;
		set => Child = value;
	}
}
