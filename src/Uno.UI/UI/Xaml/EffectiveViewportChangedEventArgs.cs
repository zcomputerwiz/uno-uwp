// Modified by WineExplorer contributors, 2026 (Apache License 2.0, section 4(b)); see WINEEXPLORER-CHANGES.md.
#nullable enable

// MUX Reference UIElementLayout.cpp (ComputeUnidimensionalMaxViewport, ComputeUnidimensionalBringIntoViewDistance), microsoft-ui-xaml main

using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Microsoft.UI.Xaml
{
	public partial class EffectiveViewportChangedEventArgs
	{
		private readonly FrameworkElement? _element;
		private List<Rect>? _viewports;

		// Uno's own, for the assemblies of the package that this one is used with
		internal EffectiveViewportChangedEventArgs(Rect effectiveViewport) : this(effectiveViewport, null)
		{
		}

		internal EffectiveViewportChangedEventArgs(Rect effectiveViewport, FrameworkElement? element)
		{
			EffectiveViewport = effectiveViewport;
			_element = element;
		}

		public Rect EffectiveViewport { get; }

		public Rect MaxViewport
		{
			get
			{
				var (x, width) = Max(Unidimensional(horizontal: true));
				var (y, height) = Max(Unidimensional(horizontal: false));
				return double.IsInfinity(x) || double.IsInfinity(y) ? Rect.Empty : new Rect(x, y, width, height);
			}
		}

		public double BringIntoViewDistanceX => BringIntoViewDistance(0, _element?.ActualWidth ?? 0, Unidimensional(horizontal: true));

		public double BringIntoViewDistanceY => BringIntoViewDistance(0, _element?.ActualHeight ?? 0, Unidimensional(horizontal: false));

		// Uno-specific: WinUI hands the viewports down while it lays out. Few handlers read these values, so they are computed when they do:
		// the scroll ports above the element and the root, nearest first, in the element's coordinates.
		private List<Rect> Viewports()
		{
			if (_viewports is null)
			{
				_viewports = new();
				DependencyObject? current = _element;
				while (current is not null)
				{
					var parent = VisualTreeHelper.GetParent(current);
					if (current != _element && current is UIElement port && (port.IsScrollPort || parent is null))
					{
						_viewports.Add(port.TransformToVisual(_element).TransformBounds(new Rect(new Point(), port.RenderSize)));
					}
					current = parent;
				}
			}
			return _viewports;
		}

		private List<(double Offset, double Length)> Unidimensional(bool horizontal)
			=> Viewports().ConvertAll(r => horizontal ? (r.X, r.Width) : (r.Y, r.Height));

		private static (double Offset, double Length) Max(List<(double Offset, double Length)> viewports)
		{
			if (viewports.Count == 0)
			{
				return (double.PositiveInfinity, double.NegativeInfinity);
			}

			double maxNear = 0, maxFar = 0, maxLength = 0;
			for (var i = viewports.Count - 1; i >= 0; i--)
			{
				var (near, length) = viewports[i];
				var far = near + length;
				if (i == viewports.Count - 1 || maxLength >= length)
				{
					// The max length matches the first viewport if there are no other viewports to consider. Or if we find a
					// smaller viewport in the way, we start again with that one.
					(maxNear, maxFar, maxLength) = (near, far, length);
				}
				else
				{
					var nearToNear = near - maxNear;
					var farToFar = far - maxFar;

					// If the current max rect is not within the rect of the new viewport, we need to project the former onto the latter.
					if (!(nearToNear <= 0 && farToFar >= 0))
					{
						(maxNear, maxFar) = Math.Abs(nearToNear) < Math.Abs(farToFar) ? (near, near + maxLength) : (far - maxLength, far);
					}
				}
			}
			return (maxNear, maxLength);
		}

		// The shortest way that makes the element visible as far as it can be. viewports: nearest first.
		private static double BringIntoViewDistance(double offset, double length, List<(double Offset, double Length)> viewports)
		{
			if (viewports.Count == 0)
			{
				return double.PositiveInfinity;
			}

			double distance = 0;
			foreach (var (near, viewportLength) in viewports)
			{
				var far = near + viewportLength;
				var nearToNear = near - offset;
				var farToFar = far - (offset + length);

				length = Math.Min(length, viewportLength);

				if (nearToNear <= 0 && farToFar >= 0)
				{
					// This element is entirely within the viewport and can be seen entirely through it; no correction is needed.
				}
				else if (nearToNear > 0 && farToFar < 0)
				{
					// The element is larger than the viewport and the max possible area is visible; no correction is needed.
					offset = near;
				}
				else if (Math.Abs(nearToNear) <= Math.Abs(farToFar))
				{
					distance += Math.Abs(nearToNear);
					offset = near;
				}
				else
				{
					distance += Math.Abs(farToFar);
					offset = far - length;
				}
			}
			return distance;
		}
	}
}
