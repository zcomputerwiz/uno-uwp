// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// A local value the application sets replaces the property's binding on Windows, unless the binding is two-way. Uno keeps
// the binding, and its next change of source overwrites the value: the Calculator's buttons bind Command to the
// DataContext in their constructor and get the real command from x:Bind later; those in a flyout that was never opened
// lost it again as their DataContext went away, so the key S (sin) did nothing.
using System.Collections.Concurrent;
using System.Reflection;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

static class LocalValues
{
    static readonly ConcurrentDictionary<(Type Type, string Name), Mux.DependencyProperty?> properties = new();

    static readonly PropertyInfo? details =
        typeof(Mux.Data.BindingExpression).GetProperty("TargetPropertyDetails", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    static readonly MethodInfo? clear =
        details?.PropertyType.GetMethod("ClearBinding", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, Type.EmptyTypes);

    static bool warned;

    /* right before the application's value is set */
    public static void Replace(object? target, string name)
    {
        if (target is not Mux.FrameworkElement element) return;
        var dp = properties.GetOrAdd((element.GetType(), name), key => RootBinding.PropertyOf(key.Type, key.Name));
        if (dp != null) Replace(element, dp);
    }

    public static void Replace(object? target, Mux.DependencyProperty dp)
    {
        if (target is not Mux.FrameworkElement element || element.GetBindingExpression(dp) is not { } binding) return;
        if (binding.ParentBinding.Mode == Mux.Data.BindingMode.TwoWay) return;
        if (details?.GetValue(binding) is not { } owner || clear == null)
        {
            if (!warned) Ccw.Log("a local value does not replace its binding: Uno's BindingExpression changed");
            warned = true;
            return;
        }
        clear.Invoke(owner, null);
        if (Ccw.Calls) Ccw.Log($"local value replaces the binding of {element.GetType().Name} {element.Name}");
    }
}
