// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// <ListView.ItemsSource><Binding Source="{StaticResource Groups}"/></ListView.ItemsSource> (XbfKit's form of a binding whose
// source is a resource, as a list has for a CollectionViewSource): Uno's reader refuses Binding.Source and the whole page
// with it. XbfLoader writes such a binding as the attached property SourceBinding.Bindings
// ("Property=Path|Source|Mode|Converter|Parameter|Near;..."); when Uno's reader sets it, the binding is made with the
// resource as its source: at once when the page being read has it, otherwise (in a template, or a resource of an element
// inside the page: Near) when the element is loaded, from the resources of its parents.
//
// And <CollectionViewSource ItemsPath="Items">: the reader cannot make a PropertyPath of a string.
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static class SourceBinding
{
    const string StaticResource = "{StaticResource ";
    static readonly XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static Mux.DependencyProperty BindingsProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Bindings", typeof(string), typeof(SourceBinding), new Mux.PropertyMetadata(null, OnBindings));

    public static string? GetBindings(Mux.DependencyObject o) => (string?)o.GetValue(BindingsProperty);

    public static void SetBindings(Mux.DependencyObject o, string? value) => o.SetValue(BindingsProperty, value);

    public static Mux.DependencyProperty ItemsPathProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "ItemsPath", typeof(string), typeof(SourceBinding), new Mux.PropertyMetadata(null, (o, e) =>
        {
            if (o is Mux.Data.CollectionViewSource source) source.ItemsPath = e.NewValue is string path ? new Mux.PropertyPath(path) : null;
        }));

    public static string? GetItemsPath(Mux.DependencyObject o) => (string?)o.GetValue(ItemsPathProperty);

    public static void SetItemsPath(Mux.DependencyObject o, string? value) => o.SetValue(ItemsPathProperty, value);

    /* <CollectionViewSource Source="{Binding Groups}"> in the resources of a page: Uno's has no data context there. The
     * page's is taken. */
    public static Mux.DependencyProperty ContextProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Context", typeof(string), typeof(SourceBinding), new Mux.PropertyMetadata(null, (o, e) =>
        {
            if (RootBinding.Root is Mux.FrameworkElement page && e.NewValue is string path)
                Mux.Data.BindingOperations.SetBinding(o, Mux.Data.CollectionViewSource.SourceProperty,
                    new Mux.Data.Binding { Source = page, Path = new Mux.PropertyPath(path.Length == 0 ? "DataContext" : "DataContext." + path) });
            else Ccw.Log($"CollectionViewSource bound to {e.NewValue}: no page");
        }));

    public static string? GetContext(Mux.DependencyObject o) => (string?)o.GetValue(ContextProperty);

    public static void SetContext(Mux.DependencyObject o, string? value) => o.SetValue(ContextProperty, value);

    static void OnBindings(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not string spec) return;
        foreach (var entry in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('=', 2);
            var f = parts[^1].Split('|');
            if (parts.Length != 2 || f.Length != 6) continue;
            var dp = RootBinding.PropertyOf(o.GetType(), parts[0]);
            if (dp == null) { Ccw.Log($"source binding {o.GetType().Name}.{parts[0]}: no such property"); continue; }
            if (f[5].Length == 0 && (RootBinding.Root as Mux.FrameworkElement)?.Resources is { } own && own.TryGetValue(f[1], out var source))
                Bind(o, dp, f, source);
            else if (o is Mux.FrameworkElement element)
            {
                void Loaded(object sender, Mux.RoutedEventArgs args)
                {
                    element.Loaded -= Loaded;
                    if (Find(element, f[1]) is { } found) Bind(element, dp, f, found);
                    else Ccw.Log($"source binding {element.GetType().Name}.{parts[0]}: no resource {f[1]}");
                }
                element.Loaded += Loaded;
            }
            else Ccw.Log($"source binding {o.GetType().Name}.{parts[0]}: no resource {f[1]} yet");
        }
    }

    static object? Find(Mux.FrameworkElement element, string key)
    {
        for (Mux.DependencyObject? d = element; d != null; d = Mux.Media.VisualTreeHelper.GetParent(d))
            if (d is Mux.FrameworkElement fe && fe.Resources.TryGetValue(key, out var v)) return v;
        return Mux.Application.Current?.Resources.TryGetValue(key, out var a) == true ? a : null;
    }

    static void Bind(Mux.DependencyObject o, Mux.DependencyProperty dp, string[] f, object source)
    {
        /* a CollectionViewSource stands for its view, and with a path for the view's current item */
        var path = source is not Mux.Data.CollectionViewSource ? f[0] : f[0].Length == 0 ? "View" : "View.CurrentItem." + f[0];
        var binding = new Mux.Data.Binding { Source = source, Path = new Mux.PropertyPath(path) };
        if (Enum.TryParse<Mux.Data.BindingMode>(f[2], out var mode)) binding.Mode = mode;
        binding.Converter = f[3].Length > 0 ? new ConverterBinding.LazyConverter(o, f[3]) : new UnpackedValue();
        if (f[4].Length > 0) binding.ConverterParameter = f[4];
        Mux.Data.BindingOperations.SetBinding(o, dp, binding);
    }

    static string? KeyOf(string? value) =>
        value?.Trim() is { } v && v.StartsWith(StaticResource, StringComparison.Ordinal) && v.EndsWith('}') &&
        v[StaticResource.Length..^1].Trim() is { Length: > 0 } key && !key.Any(char.IsWhiteSpace) ? key : null;

    public static void Rewrite(XElement root, XNamespace shimNamespace)
    {
        foreach (var source in root.DescendantsAndSelf().Where(e => e.Name.LocalName == "CollectionViewSource" && e.Attribute("ItemsPath") is { } p && !p.Value.StartsWith('{')))
        {
            source.SetAttributeValue(shimNamespace + "SourceBinding.ItemsPath", source.Attribute("ItemsPath")!.Value);
            source.Attribute("ItemsPath")!.Remove();
        }
        foreach (var element in root.Descendants().Where(e => e.Name.LocalName == "CollectionViewSource.Source" && e.Nodes().Count() == 1 &&
                                                              e.FirstNode is XElement { Name.LocalName: "Binding", HasElements: false } b &&
                                                              b.Attributes().All(a => a.Name.LocalName is "Path" or "Mode" && !a.Value.StartsWith('{'))).ToList())
        {
            element.Parent!.SetAttributeValue(shimNamespace + "SourceBinding.Context", ((XElement)element.FirstNode!).Attribute("Path")?.Value ?? "");
            element.Remove();
        }
        foreach (var element in root.Descendants().Where(e => e.Name.LocalName.Contains('.') && e.Parent != null && e.Nodes().Count() == 1 &&
                                                              e.FirstNode is XElement { Name.LocalName: "Binding", HasElements: false } b && b.Attribute("Source") != null).ToList())
        {
            var dot = element.Name.LocalName.IndexOf('.');
            var member = element.Name.LocalName[(dot + 1)..];
            var parent = element.Parent!;
            var binding = (XElement)element.FirstNode!;
            string Value(string name) => binding.Attribute(name)?.Value ?? "";
            var key = KeyOf(Value("Source"));
            var converter = Value("Converter").Length > 0 ? KeyOf(Value("Converter")) : "";
            if (parent.Name.LocalName != element.Name.LocalName[..dot] || member.Contains('.') || parent.Attribute(member) != null || key == null || converter == null ||
                binding.Attributes().Any(a => a.Name.Namespace != XNamespace.None || a.Name.LocalName is not ("Source" or "Path" or "Mode" or "Converter" or "ConverterParameter") ||
                                              a.Value.IndexOfAny([';', '|']) >= 0) || Value("ConverterParameter").StartsWith('{') || Value("Path").StartsWith('{'))
            {
                Ccw.Log($"source binding not rewritten: {binding}");
                continue;
            }
            /* a resource of an element inside what is read hides the page's */
            var near = parent.AncestorsAndSelf().Where(a => a != root || root.Parent != null).Elements()
                             .Where(r => r.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)).Descendants()
                             .Any(r => (r.Attribute(x + "Key") ?? r.Attribute(x + "Name"))?.Value == key);
            var spec = $"{member}={Value("Path")}|{key}|{Value("Mode")}|{converter}|{Value("ConverterParameter")}|{(near ? "Near" : "")}";
            var existing = parent.Attribute(shimNamespace + "SourceBinding.Bindings")?.Value;
            parent.SetAttributeValue(shimNamespace + "SourceBinding.Bindings", existing == null ? spec : existing + ";" + spec);
            element.Remove();
            if (Ccw.Tracing) Ccw.Log($"source binding: {parent.Name.LocalName} {spec}");
        }
    }
}

/* A colour, a thickness, ... that an application keeps as an object (a property of type Object: IReference<Color>) for a target of that type; every
 * other value as it is. Unbox leaves such an object alone: it is the application's. */
sealed class UnpackedValue : Microsoft.UI.Xaml.Data.IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, string language) =>
        value is NativeObject boxed && StructReference.Read(boxed.Pointer, targetType) is { } structure ? structure : value;
    public object? ConvertBack(object? value, Type targetType, object? parameter, string language) => value;
}
