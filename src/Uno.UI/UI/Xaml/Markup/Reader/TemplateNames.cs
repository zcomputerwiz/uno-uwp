// Copyright 2026 WineExplorer contributors
// SPDX-License-Identifier: Apache-2.0

#nullable enable

using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Microsoft.UI.Xaml.Markup.Reader;

/// <summary>
/// The objects of a template that have an x:Name but no Name property (a brush, a transform), which Control.GetTemplateChild
/// finds on Windows as it finds elements. They are kept with the root of the template's content.
/// </summary>
internal static class TemplateNames
{
	private static readonly ConditionalWeakTable<object, Dictionary<string, DependencyObject>> _names = new();

	internal static void Set(object root, Dictionary<string, DependencyObject> names) => _names.AddOrUpdate(root, names);

	internal static DependencyObject? Find(object? root, string? name) =>
		root is not null && name is not null && _names.TryGetValue(root, out var names) && names.TryGetValue(name, out var found) ? found : null;
}
