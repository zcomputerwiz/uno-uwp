// Copyright 2026 WineExplorer contributors
// SPDX-License-Identifier: Apache-2.0

#nullable enable

using System;

namespace Microsoft.UI.Xaml;

/// <summary>
/// The elements that the host keeps out of the tree (x:Load="False" in XAML that is read at run time). As on Windows, a setter or an
/// animation of a visual state that names one brings it into the tree.
/// </summary>
internal static class HeldBackElements
{
	/// <summary>
	/// Brings the element of a name into the tree of an element, and returns it; null when there is none.
	/// </summary>
	internal static Func<object, string, object?>? Find { get; set; }
}
