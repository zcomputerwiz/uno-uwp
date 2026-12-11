// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// A template's clip bound to its templated parent: <Grid.Clip><RectangleGeometry Rect="{Binding TemplateSettings.ClipRect,
// RelativeSource={RelativeSource TemplatedParent}}"> with a TranslateTransform whose Y is bound the same way (the
// CommandBar and AppBar templates). Uno's reader gives a geometry no templated parent, so these bindings keep their
// defaults: an empty clip rectangle hides the whole bar (Snipping Tool's "..." button). XbfLoader moves the bindings to
// the clipped element, which has the templated parent, as ClipBinding.Rect and ClipBinding.TranslateY; their values are
// passed on to the element's clip.
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;
using MuxMedia = Microsoft.UI.Xaml.Media;

namespace XamlShim.Abi;

public static class ClipBinding
{
    public static Mux.DependencyProperty RectProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Rect", typeof(Windows.Foundation.Rect), typeof(ClipBinding), new Mux.PropertyMetadata(default(Windows.Foundation.Rect), OnRect));

    public static Windows.Foundation.Rect GetRect(Mux.DependencyObject o) => (Windows.Foundation.Rect)o.GetValue(RectProperty);

    public static void SetRect(Mux.DependencyObject o, Windows.Foundation.Rect value) => o.SetValue(RectProperty, value);

    public static Mux.DependencyProperty TranslateYProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "TranslateY", typeof(double), typeof(ClipBinding), new Mux.PropertyMetadata(0.0, OnTranslateY));

    public static double GetTranslateY(Mux.DependencyObject o) => (double)o.GetValue(TranslateYProperty);

    public static void SetTranslateY(Mux.DependencyObject o, double value) => o.SetValue(TranslateYProperty, value);

    static void OnRect(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (o is Mux.UIElement { Clip: { } clip } && e.NewValue is Windows.Foundation.Rect rect) clip.Rect = rect;
    }

    static void OnTranslateY(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (o is Mux.UIElement { Clip.Transform: MuxMedia.TranslateTransform translate } && e.NewValue is double y) translate.Y = y;
    }

    /* <E.Clip><RectangleGeometry Rect="{Binding ..., RelativeSource={RelativeSource TemplatedParent}}"> (after
     * XbfLoader.RelativeSourceBindings): the binding moves to E as ClipBinding.Rect; a Y binding of the geometry's
     * TranslateTransform as ClipBinding.TranslateY */
    public static void Rewrite(XElement root, XNamespace shimNamespace)
    {
        foreach (var clip in root.Descendants().Where(e => e.Parent != null && e.Name.LocalName == e.Parent.Name.LocalName + ".Clip").ToList())
        {
            var owner = clip.Parent!;
            if (clip.Elements().Take(2).ToList() is not [{ Name.LocalName: "RectangleGeometry" } geometry]) continue;
            if (geometry.Attribute("Rect") is { } rect && IsTemplatedParentBinding(rect.Value))
            {
                owner.SetAttributeValue(shimNamespace + "ClipBinding.Rect", rect.Value);
                rect.Remove();
            }
            var translate = geometry.Elements().FirstOrDefault(t => t.Name.LocalName == "RectangleGeometry.Transform")?
                                    .Elements().FirstOrDefault(t => t.Name.LocalName == "TranslateTransform");
            if (translate?.Attribute("Y") is { } y && IsTemplatedParentBinding(y.Value))
            {
                owner.SetAttributeValue(shimNamespace + "ClipBinding.TranslateY", y.Value);
                y.Remove();
            }
            if (Ccw.Tracing && owner.Attribute(shimNamespace + "ClipBinding.Rect") is { } moved)
                Ccw.Log($"clip binding: {owner.Name.LocalName} {owner.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value} Rect {moved.Value}");
        }
    }

    static bool IsTemplatedParentBinding(string value)
    {
        var v = value.Replace(" ", "", StringComparison.Ordinal);
        return v.StartsWith("{Binding", StringComparison.Ordinal) && v.Contains("RelativeSource={RelativeSourceTemplatedParent}", StringComparison.Ordinal);
    }
}
