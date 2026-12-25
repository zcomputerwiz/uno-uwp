// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The objects of a compiled XAML page's connection IDs. FindName finds only elements of the visual tree, not visual
// states, row definitions, flyouts or state triggers, which the application's IComponentConnector.Connect also takes.
// XbfLoader writes each connection ID as the attached property XamlConnection.Id; Uno's reader sets it on the object
// as it builds it, and the object is recorded for the page being loaded.
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static unsafe class XamlConnection
{
    [ThreadStatic] static Dictionary<int, object>? current;

    public static Mux.DependencyProperty IdProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Id", typeof(string), typeof(XamlConnection), new Mux.PropertyMetadata(null, OnId));

    public static string? GetId(Mux.DependencyObject o) => (string?)o.GetValue(IdProperty);

    public static void SetId(Mux.DependencyObject o, string? value) => o.SetValue(IdProperty, value);

    /* the file an element's connection belongs to: set before Id, so that a template's element, built after the page's load,
     * can be connected to the application's component of that file */
    public static Mux.DependencyProperty HostProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Host", typeof(string), typeof(XamlConnection), new Mux.PropertyMetadata(null));

    public static string? GetHost(Mux.DependencyObject o) => (string?)o.GetValue(HostProperty);

    public static void SetHost(Mux.DependencyObject o, string? value) => o.SetValue(HostProperty, value);

    /* the connection id of the control template an element belongs to (x:Bind inside a <ControlTemplate>): the application's bindings
     * are those of the template and of the control it is applied to, not of the element. Set before Id. */
    public static Mux.DependencyProperty TemplateProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Template", typeof(string), typeof(XamlConnection), new Mux.PropertyMetadata(null));

    public static string? GetTemplate(Mux.DependencyObject o) => (string?)o.GetValue(TemplateProperty);

    public static void SetTemplate(Mux.DependencyObject o, string? value) => o.SetValue(TemplateProperty, value);

    /* the bindings of a control's template, kept as long as the control */
    sealed class TemplateBindings
    {
        public string Key = "";
        public IntPtr Pointer;
        public bool Ran;
        ~TemplateBindings() { if (Pointer != IntPtr.Zero) Ccw.ComRelease(Pointer); }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mux.DependencyObject, TemplateBindings> ofControls = new();
    static readonly System.Reflection.MethodInfo? templatedParent = typeof(Mux.FrameworkElement).GetMethod("GetTemplatedParent",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, Type.EmptyTypes);

    /* the last step of a template with bindings: they are connected to the template itself once its elements are there, and take their first
     * values then (CControlTemplate::ConnectTemplate of microsoft-ui-xaml; the compiler's code calls Initialize in Connect) */
    static void Run(TemplateBindings bindings, int template, Mux.DependencyObject control)
    {
        if (bindings.Ran || bindings.Pointer == IntPtr.Zero || control is not Mux.Controls.Control { Template: { } applied }) return;
        bindings.Ran = true;
        var p = Ccw.Get(Shim.For(applied));
        int hr = UI_Xaml_Markup_IComponentConnector_Call.Connect(bindings.Pointer, template, p);
        Ccw.ComRelease(p);
        if (Ccw.Calls || hr < 0) Ccw.Log($"bindings of {bindings.Key} for a {control.GetType().Name}: {hr:x8}");
    }

    /* the bindings (not AddRef'd) for an element of the template with this id; zero when the application has none */
    static IntPtr OfTemplate(IntPtr component, string host, int template, Mux.DependencyObject element)
    {
        if (templatedParent?.Invoke(element, null) is not Mux.DependencyObject control) return IntPtr.Zero;
        var key = host + "#" + template.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (ofControls.TryGetValue(control, out var known) && known.Key == key) return known.Pointer;
        if (Ccw.QueryInterface(component, Iids.UI_Xaml_Markup_IComponentConnector2, out var connector2) < 0) return IntPtr.Zero;
        IntPtr bindings = IntPtr.Zero, p = Ccw.Get(Shim.For(control));
        int hr = UI_Xaml_Markup_IComponentConnector2_Call.GetBindingConnector(connector2, template, p, &bindings);
        Ccw.ComRelease(connector2);
        Ccw.ComRelease(p);
        if (Ccw.Calls) Ccw.Log($"GetBindingConnector {template} of the template of a {control.GetType().Name}: {hr:x8} {(bindings != IntPtr.Zero ? "bindings" : "none")}");
        if (hr < 0) bindings = IntPtr.Zero;
        var made = new TemplateBindings { Key = key, Pointer = bindings };
        ofControls.AddOrUpdate(control, made);
        /* every element of the template is built and connected before the first of them enters the tree */
        if (element is Mux.FrameworkElement first)
        {
            void Loading(Mux.FrameworkElement s, object a)
            {
                first.Loading -= Loading;
                Run(made, template, control);
            }
            first.Loading += Loading;
        }
        return bindings;
    }

    static readonly Dictionary<string, IntPtr> hosts = new();
    [ThreadStatic] static IntPtr lastBindings;

    /* the application's component (AddRef'd) of a loaded file; a later load of the same file replaces it */
    public static void Register(string host, IntPtr component)
    {
        Ccw.ComAddRef(component);
        lock (hosts)
        {
            if (hosts.TryGetValue(host, out var old)) Ccw.ComRelease(old);
            hosts[host] = component;
        }
    }

    /* an element of a template, built after the load: the binding connector of its id (x:Bind of the template), and the
     * application's Connect, as for the page's own elements */
    internal static void ConnectLate(string host, int id, Mux.DependencyObject element)
    {
        IntPtr component;
        lock (hosts) { if (!hosts.TryGetValue(host, out component)) return; }
        if (Ccw.QueryInterface(component, Iids.UI_Xaml_Markup_IComponentConnector, out var connector) < 0) return;
        var wrapper = Shim.For(element);
        var p = Ccw.Get(wrapper);
        IntPtr bindings = IntPtr.Zero;
        try
        {
            if (GetTemplate(element) is { } t && int.TryParse(t, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var template))
            {
                int hp = UI_Xaml_Markup_IComponentConnector_Call.Connect(connector, id, p);
                var its = OfTemplate(component, host, template, element);
                int ht = its != IntPtr.Zero ? UI_Xaml_Markup_IComponentConnector_Call.Connect(its, id, p) : 0;
                Ccw.Log($"Connect {id} {element.GetType().Name} of control template {template} in {host}: {hp:x8}" + (its != IntPtr.Zero ? $", bindings {ht:x8}" : ""));
                return;
            }
            if (Ccw.QueryInterface(component, Iids.UI_Xaml_Markup_IComponentConnector2, out var connector2) >= 0)
            {
                int hb = UI_Xaml_Markup_IComponentConnector2_Call.GetBindingConnector(connector2, id, p, &bindings);
                Ccw.ComRelease(connector2);
                if (Ccw.Calls) Ccw.Log($"GetBindingConnector {id} of a template: {hb:x8} {(bindings != IntPtr.Zero ? "bindings" : "none")}");
                if (hb < 0) bindings = IntPtr.Zero;
            }
            int hr = UI_Xaml_Markup_IComponentConnector_Call.Connect(connector, id, p);
            /* the bindings of the template instance being built: the root's id gives them, the ids of its children (built after it)
             * are connected to the same object (a switch on ids that are not its own does nothing) */
            IntPtr target = bindings;
            if (bindings != IntPtr.Zero)
            {
                Ccw.ComAddRef(bindings);
                if (lastBindings != IntPtr.Zero) Ccw.ComRelease(lastBindings);
                lastBindings = bindings;
            }
            else target = lastBindings;
            int hc = target != IntPtr.Zero ? UI_Xaml_Markup_IComponentConnector_Call.Connect(target, id, p) : 0;
            Ccw.Log($"Connect {id} {element.GetType().Name} of a template in {host}: {hr:x8}" + (target != IntPtr.Zero ? $", bindings {hc:x8}" + (bindings == IntPtr.Zero ? " (of the template)" : "") : ""));
        }
        finally
        {
            if (bindings != IntPtr.Zero) Ccw.ComRelease(bindings);
            Ccw.ComRelease(p);
            Ccw.ComRelease(connector);
        }
    }

    static void OnId(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (current != null && e.NewValue is string s &&
            int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id))
            current[id] = o;
        else if (current == null && e.NewValue is string late && GetHost(o) is { } host &&
                 int.TryParse(late, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var lateId))
            ConnectLate(host, lateId, o);
    }

    /* an object of the application that is no DependencyObject */
    internal static void Record(object o, string id)
    {
        if (current != null && int.TryParse(id, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number)) current[number] = o;
    }

    /* records the connected objects built while the returned scope is open (nested pages have their own) */
    public static Scope Begin() => new(current);

    public sealed class Scope : IDisposable
    {
        readonly Dictionary<int, object>? previous;
        public Dictionary<int, object> Objects { get; } = new();

        internal Scope(Dictionary<int, object>? previous)
        {
            this.previous = previous;
            current = Objects;
        }

        public void Dispose() => current = previous;
    }
}
