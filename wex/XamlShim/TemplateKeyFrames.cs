// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// <DiscreteObjectKeyFrame Value="{Binding P, RelativeSource={RelativeSource TemplatedParent}}"/> in a control template.
// Uno's XamlReader gives the templated parent only to the FrameworkElements it builds, so such a key frame's binding has
// no source and its value is null (the Calculator's disabled buttons had no label: Foreground was animated to null).
// The template's root is marked, so that its templated parent is known while the rest of the template is read, and the
// key frame gets a binding with that control as its source.
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static partial class TemplateKeyFrames
{
    [ThreadStatic] static WeakReference<Mux.DependencyObject>? current;
    [ThreadStatic] static WeakReference<Mux.DependencyObject>? currentRoot;

    static readonly System.Reflection.MethodInfo? getTemplatedParent = typeof(Mux.DependencyObject).GetMethod("GetTemplatedParent",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, Type.EmptyTypes);

    /* on the root element of a template: an attribute, so it is set before the visual states, which are child elements */
    public static Mux.DependencyProperty RootProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Root", typeof(string), typeof(TemplateKeyFrames), new Mux.PropertyMetadata(null, OnRoot));

    public static string? GetRoot(Mux.DependencyObject o) => (string?)o.GetValue(RootProperty);

    public static void SetRoot(Mux.DependencyObject o, string? value) => o.SetValue(RootProperty, value);

    /* on a key frame: the path of its value in the templated parent */
    public static Mux.DependencyProperty PathProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Path", typeof(string), typeof(TemplateKeyFrames), new Mux.PropertyMetadata(null, OnPath));

    public static string? GetPath(Mux.DependencyObject o) => (string?)o.GetValue(PathProperty);

    public static void SetPath(Mux.DependencyObject o, string? value) => o.SetValue(PathProperty, value);

    /* the control whose template is being read */
    internal static Mux.DependencyObject? Current => current != null && current.TryGetTarget(out var parent) ? parent : null;

    /* the root element of that template: its resources are known to all objects in it */
    internal static Mux.DependencyObject? CurrentRoot => Current != null && currentRoot != null && currentRoot.TryGetTarget(out var root) ? root : null;

    static int failures;

    static void OnRoot(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        current = null;
        if (getTemplatedParent?.Invoke(o, null) is Mux.DependencyObject parent)
        {
            current = new(parent);
            currentRoot = new(o);
        }
        else if (failures++ < 5) Ccw.Log($"template key frames: {o.GetType().Name} has no templated parent" + (getTemplatedParent == null ? " (no GetTemplatedParent)" : ""));
    }

    static void OnPath(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not string path || o is not Mux.Media.Animation.ObjectKeyFrame frame) return;
        if (current == null || !current.TryGetTarget(out var parent)) return;
        Mux.Data.BindingOperations.SetBinding(frame, Mux.Media.Animation.ObjectKeyFrame.ValueProperty,
            new Mux.Data.Binding { Source = parent, Path = new Mux.PropertyPath(path), Mode = Mux.Data.BindingMode.OneWay });
    }

    [GeneratedRegex(@"^\{\s*Binding\s+(?:Path\s*=\s*)?([A-Za-z_][\w.]*)\s*,\s*RelativeSource\s*=\s*\{\s*RelativeSource\s+(?:Mode\s*=\s*)?TemplatedParent\s*\}\s*\}$")]
    internal static partial Regex TemplatedParentBinding();

    /* after XbfLoader.RelativeSourceBindings, which writes the bindings in this form */
    public static void Rewrite(XElement root, XNamespace shimNamespace)
    {
        foreach (var frame in root.Descendants().Where(e => e.Name.LocalName.EndsWith("ObjectKeyFrame", StringComparison.Ordinal)).ToList())
        {
            if (frame.Attribute("Value") is not { } value || TemplatedParentBinding().Match(value.Value.Trim()) is not { Success: true } match) continue;
            if (frame.Ancestors().FirstOrDefault(a => a.Name.LocalName is "ControlTemplate" or "DataTemplate" or "ItemsPanelTemplate")
                is not { Name.LocalName: "ControlTemplate" } template) continue;
            if (template.Elements().FirstOrDefault(e => !e.Name.LocalName.Contains('.')) is not { } top) continue;
            value.Remove();
            frame.SetAttributeValue(shimNamespace + "TemplateKeyFrames.Path", match.Groups[1].Value);
            top.SetAttributeValue(shimNamespace + "TemplateKeyFrames.Root", "True");
        }
    }
}
