// Copyright 2026 WineExplorer contributors
// SPDX-License-Identifier: Apache-2.0

#nullable enable

using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Microsoft.UI.Xaml.Markup.Reader;

/// <summary>
/// The objects of a template that FindName does not find, but Control.GetTemplateChild on Windows, where a template is one name
/// scope: those that have an x:Name but no Name property (a brush, a transform) and the items of menus, which are kept with the
/// root of the template's content, and the visual states and their groups, which are looked for on that root.
/// </summary>
internal static class TemplateNames
{
	private static readonly ConditionalWeakTable<object, Dictionary<string, DependencyObject>> _names = new();

	internal static void Set(object root, Dictionary<string, DependencyObject> names) => _names.AddOrUpdate(root, names);

	internal static DependencyObject? Find(object? root, string? name) =>
		root is null || string.IsNullOrEmpty(name) ? null
		: _names.TryGetValue(root, out var names) && names.TryGetValue(name, out var found) ? found
		: FindState(root as FrameworkElement, name);

	/// <summary>
	/// The object of a name for a setter or an animation of a visual state: the owner is the control of the template, or the root of the
	/// template's content.
	/// </summary>
	internal static DependencyObject? FindTarget(object? owner, string? name)
	{
		if (owner is null || string.IsNullOrEmpty(name))
		{
			return null;
		}

		if (_names.TryGetValue(owner, out var names) && names.TryGetValue(name, out var found))
		{
			return found;
		}

		return (owner as Controls.Control)?.GetTemplateRoot() is { } root && _names.TryGetValue(root, out names) && names.TryGetValue(name, out found)
			? found
			: null;
	}

	private static DependencyObject? FindState(FrameworkElement? root, string name)
	{
		if (root is null)
		{
			return null;
		}

		foreach (var group in VisualStateManager.GetVisualStateGroups(root))
		{
			if (group.Name == name)
			{
				return group;
			}

			foreach (var state in group.States)
			{
				if (state.Name == name)
				{
					return state;
				}
			}
		}

		return null;
	}
}
