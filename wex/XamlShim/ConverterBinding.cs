// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// <Grid.Visibility><Binding Path="P" Converter="{StaticResource K}"/></Grid.Visibility> (XbfKit's form of a binding with a
// converter). Uno's reader resolves {StaticResource K} while it reads, when the element is not yet in the tree and the
// page's resources are out of reach, and leaves Converter unset: the property then keeps the unconverted value (the
// Calculator's date page showed both of its lazy sub-layouts). XbfLoader writes such a binding as the attached property
// ConverterBinding.Bindings ("Property=Path|Key|Mode|Parameter;..."); when Uno's reader sets it, the binding is made with a
// converter that looks the key up when the binding is evaluated: in the resources of the element and its parents, then
// the application's. A parameter "@Key" is a resource, too. A fifth field, TemplatedParent or Self, is the binding's relative source
// (the condition of a state trigger in the template of Media Player's transport controls, which shows all its pages). Uno's
// reader gives the templated parent to elements only; for other objects it is the control of the template that is being read
// (TemplateKeyFrames). Without a key the binding has no converter; without a path its value is the source itself; the path
// "@Type.Member" is an attached property of the application's on the source.
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static class ConverterBinding
{
    public static Mux.DependencyProperty BindingsProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Bindings", typeof(string), typeof(ConverterBinding), new Mux.PropertyMetadata(null, OnBindings));

    public static string? GetBindings(Mux.DependencyObject o) => (string?)o.GetValue(BindingsProperty);

    public static void SetBindings(Mux.DependencyObject o, string? value) => o.SetValue(BindingsProperty, value);

    static void OnBindings(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not string spec) return;
        foreach (var entry in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split('=', 2);
            if (parts.Length != 2) continue;
            var f = parts[1].Split('|');
            var dp = RootBinding.PropertyOf(o.GetType(), parts[0]);
            if (dp == null) { Ccw.Log($"converter binding {o.GetType().Name}.{parts[0]}: no such property"); continue; }
            var binding = new Mux.Data.Binding { Path = new Mux.PropertyPath(f[0]) };
            if (f[1].Length > 0) binding.Converter = new LazyConverter(o, f[1], f.Length > 3 && f[3].StartsWith('@') ? f[3][1..] : null);
            if (f.Length > 2 && f[2].Length > 0 && Enum.TryParse<Mux.Data.BindingMode>(f[2], out var mode)) binding.Mode = mode;
            if (f.Length > 3 && f[3].Length > 0 && f[3][0] != '@') binding.ConverterParameter = f[3];
            if (f[0].StartsWith('@'))
            {
                var dot = f[0].LastIndexOf('.');
                var of = f.Length > 4 && f[4] == "TemplatedParent" ? TemplateKeyFrames.Current : o;
                if (of == null || NativeControls.FindProperty(f[0][1..dot], f[0][(dot + 1)..]) is not { } attached)
                {
                    Ccw.Log($"converter binding {o.GetType().Name}.{parts[0]} = {f[0]}: no {(of == null ? "templated parent" : "such property")}");
                    continue;
                }
                binding.Source = new AttachedValue(of, attached);
                binding.Path = new Mux.PropertyPath(nameof(AttachedValue.Value));
            }
            else if (f.Length > 4 && Enum.TryParse<Mux.Data.RelativeSourceMode>(f[4], out var relative))
            {
                if (relative != Mux.Data.RelativeSourceMode.TemplatedParent || o is Mux.FrameworkElement) binding.RelativeSource = new Mux.Data.RelativeSource(relative);
                else if (TemplateKeyFrames.Current is { } parent) binding.Source = parent;
                else { Ccw.Log($"converter binding {o.GetType().Name}.{parts[0]}: no templated parent"); continue; }
            }
            /* an object of the application that is not over its stand-in (a layout whose base class comes from the package's library) reads its
             * properties from the object that it is over */
            var target = NativeControls.SeparateNative(o) is var native && native != IntPtr.Zero && Shim.UnoOf(native) is Mux.DependencyObject own ? own : o;
            Mux.Data.BindingOperations.SetBinding(target, dp, binding);
            if (Ccw.Tracing && o is Mux.FrameworkElement traced)
            {
                var (name, path) = (parts[0], f[0]);
                traced.Loaded += (_, _) =>
                {
                    var e = traced.GetBindingExpression(dp);
                    Ccw.Log($"converter binding {o.GetType().Name} {traced.Name}.{name} = {path}: templated parent {traced.GetTemplatedParent()?.GetType().Name ?? "none"}, " +
                            $"item {e?.DataItem?.GetType().Name ?? (e == null ? "no expression" : "null")}, value {traced.GetValue(dp)?.GetType().Name ?? "null"}, local {traced.ReadLocalValue(dp)?.GetType().Name}");
                };
            }
        }
    }

    internal sealed class LazyConverter(Mux.DependencyObject owner, string key, string? parameterKey = null) : Mux.Data.IValueConverter
    {
        readonly WeakReference<Mux.DependencyObject> owner = new(owner);
        /* where an object that is no element, or is not in the tree yet, finds the resources of its template */
        readonly WeakReference<Mux.DependencyObject>? template = TemplateKeyFrames.CurrentRoot is { } root ? new(root) : null;
        Mux.Data.IValueConverter? converter;

        object? resource;

        Mux.Data.IValueConverter? Find() => converter ??= Resource(key) as Mux.Data.IValueConverter;

        object? Parameter(object? given) => parameterKey == null ? given : resource ??= Resource(parameterKey);

        object? Resource(string key)
        {
            object? found = null;
            if (template != null && template.TryGetTarget(out var t)) found = InTree(t, key);
            owner.TryGetTarget(out var o);
            found = InTree(o, key) ?? found;
            if (found == null && Mux.Application.Current?.Resources.TryGetValue(key, out var a) == true) found = a;
            return found;
        }

        static object? InTree(Mux.DependencyObject? o, string key)
        {
            for (var d = o; d != null; d = d is Mux.UIElement ? Mux.Media.VisualTreeHelper.GetParent(d) : null)
                if (d is Mux.FrameworkElement fe && fe.Resources.TryGetValue(key, out var v)) return v;
            return null;
        }

        public object? Convert(object? value, Type targetType, object? parameter, string language) =>
            Find() is { } c ? c.Convert(value, targetType, Parameter(parameter), language) : Mux.DependencyProperty.UnsetValue;

        public object? ConvertBack(object? value, Type targetType, object? parameter, string language) =>
            Find() is { } c ? c.ConvertBack(value, targetType, Parameter(parameter), language) : Mux.DependencyProperty.UnsetValue;
    }
}

/* one property of one object, as the source of a binding */
public sealed class AttachedValue : System.ComponentModel.INotifyPropertyChanged
{
    readonly WeakReference<Mux.DependencyObject> owner;
    readonly Mux.DependencyProperty property;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    internal AttachedValue(Mux.DependencyObject owner, Mux.DependencyProperty property)
    {
        (this.owner, this.property) = (new(owner), property);
        owner.RegisterPropertyChangedCallback(property, (_, _) => PropertyChanged?.Invoke(this, new(nameof(Value))));
    }

    public object? Value => owner.TryGetTarget(out var o) ? o.GetValue(property) : null;
}
