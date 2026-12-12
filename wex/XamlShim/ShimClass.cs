// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Uno has one class for a control that both Windows.UI.Xaml and WinUI 2 define (DropDownButton, SplitButton,
// NavigationView): Microsoft.UI.Xaml.Controls.X. Its shim is WinUI 2's when there is one (Shim.FindShimType), so an
// application that uses the other (Snipping Tool: WinUI 2's DropDownButton, Windows.UI.Xaml's elsewhere) gets the wrong
// interfaces and its x:Name connection fails (E_NOINTERFACE, the field stays null). XbfLoader marks each element of such
// a class with ShimClass.Name, the shim class of the namespace it was written in; the object is wrapped in that shim
// as soon as the reader sets the mark, before anything else hands it out.
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static class ShimClass
{
    public static Mux.DependencyProperty NameProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Name", typeof(string), typeof(ShimClass), new Mux.PropertyMetadata(null, OnName));

    public static string? GetName(Mux.DependencyObject o) => (string?)o.GetValue(NameProperty);

    public static void SetName(Mux.DependencyObject o, string? value) => o.SetValue(NameProperty, value);

    static void OnName(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not string name || typeof(ShimClass).Assembly.GetType("XamlShim.Abi." + name) is not { } type) return;
        if (Ccw.Wrapped(o) is { } existing)
        {
            if (existing.GetType() != type) Ccw.Log($"ShimClass: {o.GetType().Name} already handed out as {existing.GetType().Name}, not {name}");
            return;
        }
        Ccw.Wrap(o, () =>
        {
            var s = (ShimObject)Activator.CreateInstance(type)!;
            s.UnoObject = o;
            return s;
        });
    }

    const string presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    static readonly string[] presentationNamespaces = { "Controls.", "Controls.Primitives." };

    /* mark the elements whose class has both a Windows.UI.Xaml and a WinUI 2 shim */
    public static void Rewrite(XElement root, XNamespace shimNamespace)
    {
        foreach (var e in root.DescendantsAndSelf())
        {
            var local = e.Name.LocalName;
            if (local.Contains('.')) continue;   /* a property element */
            string? chosen = null;
            if (e.Name.NamespaceName == presentation)
            {
                foreach (var ns in presentationNamespaces)
                {
                    var rest = (ns + local).Replace('.', '_');
                    if (Exists("UI_Xaml_" + rest) && Exists("Microsoft_UI_Xaml_" + rest)) { chosen = "UI_Xaml_" + rest; break; }
                }
            }
            else if (e.Name.NamespaceName.StartsWith("using:Microsoft.UI.Xaml.", StringComparison.Ordinal))
            {
                var rest = (e.Name.NamespaceName["using:Microsoft.UI.Xaml.".Length..] + "." + local).Replace('.', '_');
                if (Exists("UI_Xaml_" + rest) && Exists("Microsoft_UI_Xaml_" + rest)) chosen = "Microsoft_UI_Xaml_" + rest;
            }
            if (chosen != null) e.SetAttributeValue(shimNamespace + "ShimClass.Name", chosen);
        }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> exists = new();

    static bool Exists(string name) => exists.GetOrAdd(name, n =>
        typeof(ShimClass).Assembly.GetType("XamlShim.Abi." + n) is { } t && typeof(ShimObject).IsAssignableFrom(t) && !t.IsAbstract &&
        !typeof(ShimFactory).IsAssignableFrom(t));
}
