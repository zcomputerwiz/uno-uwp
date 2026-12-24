// Copyright 2026 WineExplorer contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace Microsoft.UI.Xaml.Controls;

/// <summary>
/// The title bar the application's content is extended into, as the host that draws the caption buttons tells it (XamlShim):
/// what CoreApplicationViewTitleBar.Height, IsVisible and ExtendViewIntoTitleBar are on Windows. The height is 0 while the
/// view is not extended, and without such a host.
/// </summary>
internal static class HostTitleBar
{
	internal static double Height { get; private set; }

	internal static bool IsVisible { get; private set; }

	internal static event Action Changed;

	internal static void Set(double height, bool visible)
	{
		if (Height == height && IsVisible == visible)
		{
			return;
		}

		Height = height;
		IsVisible = visible;
		Changed?.Invoke();
	}
}
