// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// <Border><TemplateBinding Property="Content"/></Border> in a control template: the child of a Border or a Viewbox is no public
// dependency property, in Uno as on Windows, so Uno's reader cannot bind it (Media Player's transport controls hold all the
// pages of the program this way). XbfLoader writes TemplateChild.Path="Content" instead: a property of our own is bound to the
// control, and its value becomes the child.
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static class TemplateChild
{
    public static Mux.DependencyProperty PathProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Path", typeof(string), typeof(TemplateChild), new Mux.PropertyMetadata(null, OnPath));

    public static string? GetPath(Mux.DependencyObject o) => (string?)o.GetValue(PathProperty);

    public static void SetPath(Mux.DependencyObject o, string? value) => o.SetValue(PathProperty, value);

    static readonly Mux.DependencyProperty valueProperty = Mux.DependencyProperty.RegisterAttached(
        "Value", typeof(object), typeof(TemplateChild), new Mux.PropertyMetadata(null, OnValue));

    static void OnPath(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not string path) return;
        Mux.Data.BindingOperations.SetBinding(o, valueProperty, new Mux.Data.Binding
        {
            Path = new Mux.PropertyPath(path), Mode = Mux.Data.BindingMode.OneWay, RelativeSource = new Mux.Data.RelativeSource(Mux.Data.RelativeSourceMode.TemplatedParent)
        });
    }

    static void OnValue(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        var child = e.NewValue as Mux.UIElement;
        if (child == null && e.NewValue != null) Ccw.Log($"template child of a {o.GetType().Name}: a {e.NewValue.GetType().Name} is no element");
        switch (o)
        {
        case Mux.Controls.Border border: border.Child = child; break;
        case Mux.Controls.Viewbox box: box.Child = child; break;
        }
    }
}
