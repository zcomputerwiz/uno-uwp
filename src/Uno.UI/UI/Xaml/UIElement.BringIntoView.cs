// Modified by WineExplorer on branch wex/uno-ui-7.0.65 (Uno 7.0.65, commit 30034eef): a request can be forced into
// view. Changed lines are marked WINEEXPLORER CHANGE; see WINEEXPLORER-CHANGES.md.
using System;
using Windows.Foundation;

namespace Microsoft.UI.Xaml;

public partial class UIElement
{
	/// <summary>
	/// Called before the BringIntoViewRequested event occurs.
	/// </summary>
	/// <param name="e">Event args.</param>
	protected virtual void OnBringIntoViewRequested(BringIntoViewRequestedEventArgs e)
	{
	}

	/// <summary>
	/// Initiates a request to the XAML framework to bring the element into view within any scrollable regions it is contained within.
	/// </summary>
	public void StartBringIntoView()
	{
		var bringIntoViewOptions = new BringIntoViewOptions()
		{
			AnimationDesired = true,
		};

		StartBringIntoView(bringIntoViewOptions);
	}

	/// <summary>
	/// Initiates a request to the XAML framework to bring the element into view using the specified options.
	/// </summary>
	/// <param name="options">Options.</param>
	public void StartBringIntoView(BringIntoViewOptions options) => StartBringIntoView(options, forceIntoView: false);

	/// <summary>
	/// WINEEXPLORER CHANGE (BXAML-37): <paramref name="forceIntoView"/> brings the element into view even in a
	/// ScrollViewer whose BringIntoViewOnFocusChange is false, as WinUI's CUIElement::BringIntoView does.
	/// </summary>
	internal void StartBringIntoView(BringIntoViewOptions options, bool forceIntoView)
	{
		if (options is null)
		{
			throw new ArgumentNullException(nameof(options));
		}

		if (Visibility == Visibility.Collapsed || this is FrameworkElement { IsLoaded: false })
		{
			// Element must be loaded and visible for bring into view.
			return;
		}

		Rect targetRect;
		if (options.TargetRect != null)
		{
			targetRect = options.TargetRect.Value;
		}
		else
		{
			targetRect = new Rect(0, 0, RenderSize.Width, RenderSize.Height);
		}


		var args = new BringIntoViewRequestedEventArgs()
		{
			AnimationDesired = options.AnimationDesired,
			HorizontalOffset = options.HorizontalOffset,
			VerticalOffset = options.VerticalOffset,
			HorizontalAlignmentRatio = options.HorizontalAlignmentRatio,
			VerticalAlignmentRatio = options.VerticalAlignmentRatio,
			TargetRect = targetRect,
			OriginalSource = this,
			TargetElement = this,
			ForceIntoView = forceIntoView, // WINEEXPLORER CHANGE (BXAML-37)
		};

		RaiseEvent(BringIntoViewRequestedEvent, args);
	}
}
