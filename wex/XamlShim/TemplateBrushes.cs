// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// <SolidColorBrush x:Key="K" Color="{Binding P.Color, RelativeSource={RelativeSource TemplatedParent}}"/> in the resources
// of a control template (the buttons and borders of the Calculator's equation rows have the colour of their line). Uno
// gives a resource no templated parent, so the binding has no source and the brush stays transparent. As for key frames
// (TemplateKeyFrames), the template's root is marked and the brush gets a binding with the control as its source.
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static partial class TemplateBrushes
{
    public static Mux.DependencyProperty ColorPathProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "ColorPath", typeof(string), typeof(TemplateBrushes), new Mux.PropertyMetadata(null, OnColorPath));

    public static string? GetColorPath(Mux.DependencyObject o) => (string?)o.GetValue(ColorPathProperty);

    public static void SetColorPath(Mux.DependencyObject o, string? value) => o.SetValue(ColorPathProperty, value);

    static int failures;

    static void OnColorPath(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not string path || o is not Mux.Media.SolidColorBrush brush) return;
        if (TemplateKeyFrames.Current is not { } parent)
        {
            if (failures++ < 5) Ccw.Log($"template brush {path}: no templated parent");
            return;
        }
        Mux.Data.BindingOperations.SetBinding(brush, Mux.Media.SolidColorBrush.ColorProperty,
            new Mux.Data.Binding { Source = parent, Path = new Mux.PropertyPath(path), Mode = Mux.Data.BindingMode.OneWay });
    }

    /* after XbfLoader.RelativeSourceBindings, which writes the bindings in this form */
    public static void Rewrite(XElement root, XNamespace shimNamespace)
    {
        foreach (var brush in root.Descendants().Where(e => e.Name.LocalName == "SolidColorBrush").ToList())
        {
            if (brush.Attribute("Color") is not { } color ||
                TemplateKeyFrames.TemplatedParentBinding().Match(color.Value.Trim()) is not { Success: true } match) continue;
            if (brush.Ancestors().FirstOrDefault(a => a.Name.LocalName is "ControlTemplate" or "DataTemplate" or "ItemsPanelTemplate")
                is not { Name.LocalName: "ControlTemplate" } template) continue;
            if (template.Elements().FirstOrDefault(e => !e.Name.LocalName.Contains('.')) is not { } top) continue;
            color.Remove();
            brush.SetAttributeValue(shimNamespace + "TemplateBrushes.ColorPath", match.Groups[1].Value);
            top.SetAttributeValue(shimNamespace + "TemplateKeyFrames.Root", "True");
        }
    }
}
