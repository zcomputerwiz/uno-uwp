// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The classes that exist twice: Windows.UI.Xaml.Controls.ProgressBar and WinUI 2's Microsoft.UI.Xaml.Controls.ProgressBar are one
// class of Uno's, but two for an application, with interfaces of their own. An object is the WinUI 2 one when the application
// asked for it: an element of a page in WinUI 2's namespace (marked while the page is read), or an object made by its WinUI 2
// name. The objects such a control makes itself (its event arguments, its items) follow the control. Everything else is Windows'.
using System.Collections.Concurrent;
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static class WinUi2
{
    const string winui2 = "Microsoft.UI.Xaml.";
    const string shimWinUi2 = "XamlShim.Abi.Microsoft_UI_Xaml_", shimWindows = "XamlShim.Abi.UI_Xaml_";

    /* class name without its namespace's first part ("Controls.ProgressBar") -> both shims, or null when it is no double */
    static readonly ConcurrentDictionary<string, (Type WinUi2, Type Windows)?> doubles = new();
    /* the WinUI 2 controls the application has used, by simple name */
    static readonly ConcurrentDictionary<string, bool> used = new();

    public static Mux.DependencyProperty KindProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Kind", typeof(string), typeof(WinUi2), new Mux.PropertyMetadata(null, (_, e) => { if (e.NewValue is string name) Use(name); }));

    public static string? GetKind(Mux.DependencyObject o) => (string?)o.GetValue(KindProperty);

    public static void SetKind(Mux.DependencyObject o, string? value) => o.SetValue(KindProperty, value);

    static (Type WinUi2, Type Windows)? Double(string rest) => doubles.GetOrAdd(rest, r =>
    {
        static Type? Shim(string name) => typeof(WinUi2).Assembly.GetType(name) is { IsAbstract: false } t && typeof(ShimObject).IsAssignableFrom(t) &&
                                          !typeof(ShimFactory).IsAssignableFrom(t) ? t : null;
        var name = r.Replace('.', '_');
        return Shim(shimWinUi2 + name) is { } a && Shim(shimWindows + name) is { } b ? (a, b) : null;
    });

    /* the application uses WinUI 2's control of this simple name */
    static void Use(string simple)
    {
        used.TryAdd(simple, true);
        if (simple is "RefreshContainer" or "RefreshVisualizer") used.TryAdd("Refresh", true);
        if (simple == "ColorPicker") used.TryAdd("Color", true);
        if (simple == "CommandBarFlyout") used.TryAdd("CommandBarFlyoutCommandBar", true);
    }

    /* an object is made by its class name */
    internal static void Made(string className)
    {
        if (className.StartsWith(winui2, StringComparison.Ordinal)) Use(className[(className.LastIndexOf('.') + 1)..]);
    }

    /* the shim class of an object whose class exists twice; null for the others */
    internal static Type? ShimOf(object uno)
    {
        if (uno.GetType().FullName is not { } full || !full.StartsWith(winui2, StringComparison.Ordinal) ||
            Double(full[winui2.Length..]) is not { } both) return null;
        if (uno is Mux.DependencyObject d && GetKind(d) != null) return both.WinUi2;
        /* not the control itself, which would be marked: <ProgressBar> beside <muxc:ProgressBar> is Windows' */
        var simple = uno.GetType().Name;
        foreach (var name in used.Keys)
            if (simple.Length > name.Length && simple.StartsWith(name, StringComparison.Ordinal)) return both.WinUi2;
        return both.Windows;
    }

    /* the elements of a page that name WinUI 2's class of a double: before anything else rewrites them */
    internal static void Mark(XElement root, XNamespace shimNamespace)
    {
        foreach (var e in root.DescendantsAndSelf())
        {
            var ns = e.Name.NamespaceName;
            if (!ns.StartsWith("using:" + winui2, StringComparison.Ordinal) || e.Name.LocalName.Contains('.')) continue;
            if (ns.IndexOf('?') is var cut and > 0) ns = ns[..cut];
            if (Double(ns[("using:" + winui2).Length..] + "." + e.Name.LocalName) is null) continue;
            /* the first attribute: the object must be known before its connection id hands it to the application */
            var attributes = e.Attributes().ToList();
            e.ReplaceAttributes(new XAttribute(shimNamespace + "WinUi2.Kind", e.Name.LocalName), attributes);
        }
    }
}
