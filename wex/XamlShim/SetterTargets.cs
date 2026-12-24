// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// <Setter Target="Name.Property"> of a compiled page's visual states. Uno resolves the name with FindName when the state
// is entered, and FindName finds only elements of the visual tree: a setter of a row or column definition, or of a state
// trigger, did nothing (the Calculator's Scientific and Programmer rows kept the height 0). On Windows every x:Name of the
// page is a target. The setters and the objects they name are marked here, recorded as Uno's reader builds them, and
// joined after the load. Those of a template belong to its own name scope, which is built for each control: a setter of
// a named transform or brush there (the knob of the Calculator's graph and equation switch) is written as a path from the
// element that has it, which FindName does find.
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static class SetterTargets
{
    static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [ThreadStatic] static Scope? current;

    /* on an object a setter names: its x:Name */
    public static Mux.DependencyProperty ObjectProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Object", typeof(string), typeof(SetterTargets), new Mux.PropertyMetadata(null, (o, e) =>
        {
            if (current != null && e.NewValue is string name) current.Objects.TryAdd(name, o);
        }));

    public static string? GetObject(Mux.DependencyObject o) => (string?)o.GetValue(ObjectProperty);

    public static void SetObject(Mux.DependencyObject o, string? value) => o.SetValue(ObjectProperty, value);

    /* on a setter: the name in its Target */
    public static Mux.DependencyProperty TargetProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Target", typeof(string), typeof(SetterTargets), new Mux.PropertyMetadata(null, (o, e) =>
        {
            if (current != null && e.NewValue is string name && o is Mux.Setter setter) current.Setters.Add((name, setter));
        }));

    public static string? GetTarget(Mux.DependencyObject o) => (string?)o.GetValue(TargetProperty);

    public static void SetTarget(Mux.DependencyObject o, string? value) => o.SetValue(TargetProperty, value);

    static bool InTemplate(XElement e) => e.Ancestors().Any(a => a.Name.LocalName is "DataTemplate" or "ControlTemplate" or "ItemsPanelTemplate");

    static bool IsElement(XElement e) => XbfLoader.UnoType(e.Name.LocalName) is not { } type || typeof(Mux.UIElement).IsAssignableFrom(type);

    /* "SwitchKnob" and "RenderTransform" for the TranslateTransform of <Grid x:Name="SwitchKnob"><Grid.RenderTransform>, or
     * null if it is not reached through properties and transform groups; an element without a name gets one */
    static (string Element, string Path)? PathTo(XElement named)
    {
        var path = new List<string>();
        for (var e = named; ; )
        {
            if (e.Parent is not { } parent) return null;
            var owner = parent;
            int dot = parent.Name.LocalName.IndexOf('.');
            if (dot > 0)
            {
                if (parent.Parent == null) return null;
                owner = parent.Parent;
                path.Insert(0, parent.Name.LocalName[(dot + 1)..]);
            }
            if (owner.Name.LocalName == "TransformGroup")
            {
                if (dot > 0) path.RemoveAt(0);
                int index = parent.Elements().Where(c => !c.Name.LocalName.Contains('.')).TakeWhile(c => c != e).Count();
                path.Insert(0, $"Children[{index}]");
            }
            else if (dot < 0) return null;
            if (IsElement(owner))
            {
                if (owner.Attribute(X + "Name") is not { } name)
                    owner.SetAttributeValue(X + "Name", "wexSetterOwner_" + named.Attribute(X + "Name")!.Value);
                return (owner.Attribute(X + "Name")!.Value, string.Join('.', path));
            }
            e = owner;
        }
    }

    public static void RewriteTemplates(XElement root)
    {
        foreach (var setter in root.Descendants().Where(e => e.Name.LocalName == "Setter" && e.Parent?.Name.LocalName == "VisualState.Setters").ToList())
        {
            if (setter.Attribute("Target")?.Value is not { } target || target.StartsWith('{')) continue;
            int dot = target.IndexOf('.');
            if (dot <= 0) continue;
            var template = setter.Ancestors().FirstOrDefault(a => a.Name.LocalName is "DataTemplate" or "ControlTemplate" or "ItemsPanelTemplate");
            var name = target[..dot].Trim();
            if (template?.Descendants().FirstOrDefault(e => e.Attribute(X + "Name")?.Value == name) is not { } named || IsElement(named)) continue;
            if (PathTo(named) is { } found) setter.SetAttributeValue("Target", $"{found.Element}.{found.Path}{target[dot..]}");
        }
    }

    public static void Rewrite(XElement root, XNamespace shimNamespace)
    {
        RewriteTemplates(root);
        var names = new HashSet<string>();
        foreach (var setter in root.Descendants().Where(e => e.Name.LocalName == "Setter" && e.Parent?.Name.LocalName == "VisualState.Setters").ToList())
        {
            if (setter.Attribute("Target")?.Value is not { } target || target.StartsWith('{') || InTemplate(setter)) continue;
            int dot = target.IndexOf('.');
            if (dot <= 0) continue;
            var name = target[..dot].Trim();
            names.Add(name);
            setter.SetAttributeValue(shimNamespace + "SetterTargets.Target", name);
        }
        if (names.Count == 0) return;
        foreach (var e in root.DescendantsAndSelf().ToList())
            if (e.Attribute(X + "Name")?.Value is { } n && names.Contains(n) && !InTemplate(e))
                e.SetAttributeValue(shimNamespace + "SetterTargets.Object", n);
    }

    /* an object whose Tag is the page's property: the setter's value is set on the page while the state is active. The
     * application registers the property as its class is initialized, maybe after the load, so it is looked up on use. */
    static Mux.DependencyObject PageProperty(Mux.DependencyObject page, string pageClass, string name)
    {
        var relay = new Mux.Controls.Border();
        relay.RegisterPropertyChangedCallback(Mux.FrameworkElement.TagProperty, (_, _) =>
        {
            var dp = DependencyProperties.Registered.FirstOrDefault(r => r.Key.Name == name && NativeTypes.NativeName(r.Key.Owner) is { } owner &&
                                                                         owner.Split(',')[0].Trim().Split('.').Last() == pageClass).Value;
            if (dp == null || Shim.For(dp) is not UI_Xaml_DependencyProperty shim) { Ccw.Log($"visual state setter: {pageClass}.{name} not registered"); return; }
            if (Ccw.Calls) Ccw.Log($"visual state setter: {pageClass}.{name} = {relay.Tag ?? "cleared"}");
            if (relay.Tag is not { } value) page.ClearValue(dp);
            else page.SetValue(dp, value is string text ? Mux.Markup.XamlBindingHelper.ConvertValue(shim.PropertyType, text) : value);
        });
        return relay;
    }

    public static Scope Begin() => new(current);

    public sealed class Scope : IDisposable
    {
        readonly Scope? previous;
        internal readonly Dictionary<string, Mux.DependencyObject> Objects = new();
        internal readonly List<(string Name, Mux.Setter Setter)> Setters = new();

        internal Scope(Scope? previous)
        {
            this.previous = previous;
            current = this;
        }

        /* after the build: the setters get the objects themselves */
        /* root: the page itself, whose x:Name is no element of the content (the Calculator's Graphing page sets its own
         * property: Target="Control.IsSmallState")
         * heldBack: the names of the elements that are taken out of the page after the build (x:Load="False"): their setters keep the
         * name, so that the state that sets them brings them in (HeldBackElements); the object would be set where nobody sees it */
        public void Join(string? rootName, object? root, string pageClass, IEnumerable<string>? heldBack = null)
        {
            int joined = 0;
            if (!string.IsNullOrEmpty(rootName) && root is Mux.DependencyObject page) Objects.TryAdd(rootName, page);
            var names = heldBack?.ToHashSet();
            foreach (var (name, setter) in Setters)
            {
                if (setter.Target is not { Target: null } path || names?.Contains(name) == true) continue;
                if (Objects.TryGetValue(name, out var o))
                {
                    joined++;
                    /* a property of the application's page class: Uno's object is a plain UserControl or Page without it */
                    if (ReferenceEquals(o, root) && path.Path?.Path is { } own && !own.StartsWith('(') && RootBinding.PropertyOf(o.GetType(), own) == null)
                    {
                        path.Target = PageProperty(o, pageClass, own);
                        path.Path = new Mux.PropertyPath("Tag");
                    }
                    else path.Target = o;
                }
                else Ccw.Log($"visual state setter: {name} not found");
            }
            if (Ccw.Calls && Setters.Count > 0) Ccw.Log($"visual state setters: {joined} of {Setters.Count} joined to {Objects.Count} objects");
        }

        public void Dispose() => current = previous;
    }
}
