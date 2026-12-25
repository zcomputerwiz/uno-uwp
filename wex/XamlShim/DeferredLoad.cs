// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// x:Load="False" of compiled XAML. On Windows such an element does not exist until FindName (or the generated code's
// x:Bind realization) asks for it: then it is created, the application's IComponentConnector.Connect receives it and
// its connected children, and it enters the tree, so its Loaded comes after the application has set it up. Uno's
// XamlReader ignores x:Load, so XbfLoader builds the element with the rest and hands it here: it is taken out of its
// parent and its connections are held back until FindName on the page (or an element of it) names it, or a setter or an
// animation of a visual state does (Uno change 26).
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;
using UnoControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

static unsafe class DeferredLoad
{
    static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal sealed class Entry
    {
        public required string Name;
        public required HashSet<int> Ids;
        public int? OwnId;
        public Mux.FrameworkElement? Element;
        public Mux.DependencyObject? Parent;
        public object? Root;
        public IntPtr Component, Bindings;
        public readonly Dictionary<int, object> Objects = new();
    }

    static readonly List<Entry> waiting = new();

    /* the x:Load="False" elements of a page with an x:Name, and the connection IDs of each one's subtree (its own
     * included); the attribute is removed, so the reader builds them like the rest */
    public static List<Entry> Collect(XElement top)
    {
        var entries = new List<Entry>();
        foreach (var e in top.Descendants().ToList())
        {
            var load = e.Attribute(X + "Load");
            if (load == null) continue;
            load.Remove();
            if (!string.Equals(load.Value.Trim(), "False", StringComparison.OrdinalIgnoreCase)) continue;
            if (e.Attribute(X + "Name")?.Value is not { Length: > 0 } name) continue;
            /* an element inside another deferred one comes with it */
            if (entries.Any(other => e.Ancestors().Any(a => a.Attribute(X + "Name")?.Value == other.Name))) continue;
            var ids = e.DescendantsAndSelf().Select(d => d.Attribute(X + "ConnectionId")?.Value)
                       .Where(v => v != null).Select(v => int.Parse(v!, System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
            int? own = e.Attribute(X + "ConnectionId")?.Value is { } v ? int.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : null;
            entries.Add(new Entry { Name = name, Ids = ids, OwnId = own });
        }
        return entries;
    }

    /* after the build: each element leaves its parent, keeping the objects of its connections */
    public static void Detach(List<Entry> entries, Mux.UIElement built, object? root, IntPtr component, Dictionary<int, object> connected)
    {
        Mux.HeldBackElements.Find = Realize;
        foreach (var entry in entries)
        {
            var element = (entry.OwnId is int own && connected.TryGetValue(own, out var byId) ? byId : null) as Mux.FrameworkElement
                          ?? (built as Mux.FrameworkElement)?.FindName(entry.Name) as Mux.FrameworkElement;
            if (element == null || ReferenceEquals(element, built)) { Ccw.Log($"x:Load {entry.Name}: not found, left loaded"); continue; }
            foreach (var id in entry.Ids)
            {
                object? o = connected.TryGetValue(id, out var c) ? c : id == entry.OwnId ? element : null;
                if (o != null) entry.Objects[id] = o;
            }
            var parent = element.Parent;
            switch (parent)
            {
            case UnoControls.Panel panel:
                TakeOut(panel, element);
                break;
            case UnoControls.Border border:
                border.Child = null;
                break;
            case UnoControls.ContentControl control when ReferenceEquals(control.Content, element):
                control.Content = null;
                break;
            case UnoControls.UserControl user when ReferenceEquals(user.Content, element):
                user.Content = null;
                break;
            default:
                Ccw.Log($"x:Load {entry.Name}: parent {parent?.GetType().Name ?? "none"} not supported, left loaded");
                continue;
            }
            entry.Element = element;
            entry.Parent = parent;
            entry.Root = root;
            Ccw.ComAddRef(component);
            entry.Component = component;
            lock (waiting) waiting.Add(entry);
            if (Ccw.Calls) Ccw.Log($"x:Load {entry.Name}: deferred ({entry.Ids.Count} connections)");
        }
    }

    /* the page's x:Bind connector receives the realized elements too */
    public static void SetBindings(List<Entry> entries, IntPtr bindings)
    {
        if (bindings == IntPtr.Zero) return;
        foreach (var entry in entries.Where(e => e.Element != null))
        {
            Ccw.ComAddRef(bindings);
            entry.Bindings = bindings;
        }
    }

    /* a connection held back: of an element that was taken out (one left loaded is connected as usual) */
    public static bool IsDeferred(List<Entry> entries, int id) => entries.Any(e => e.Element != null && e.Ids.Contains(id));

    /* FindName on owner: a deferred element of the page owner belongs to, or of a page inside owner, is realized */
    public static Mux.FrameworkElement? Realize(object? owner, string? name)
    {
        if (name == null || owner == null) return null;
        Entry? entry;
        lock (waiting)
        {
            entry = waiting.FirstOrDefault(e => e.Name == name && ReferenceEquals(e.Root, owner)) ??
                    waiting.FirstOrDefault(e => e.Name == name && IsInside(e.Parent, owner));
            if (entry == null) return null;
            waiting.Remove(entry);
        }
        var element = entry.Element!;
        switch (entry.Parent)
        {
        case UnoControls.Panel panel: PutBack(panel, element); break;
        case UnoControls.Border border: border.Child = element; break;
        case UnoControls.ContentControl control: control.Content = element; break;
        case UnoControls.UserControl user: user.Content = element; break;
        }
        Connect(entry);
        return element;
    }

    /* the children that a panel's page gave it, in their order: which one lies over the other, whatever is loaded first */
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnoControls.Panel, List<Mux.UIElement>> order = new();

    internal static void TakeOut(UnoControls.Panel panel, Mux.UIElement element)
    {
        if (!order.TryGetValue(panel, out _)) order.Add(panel, panel.Children.ToList());
        panel.Children.Remove(element);
    }

    /* after the nearest one before it that is there */
    internal static void PutBack(UnoControls.Panel panel, Mux.UIElement element)
    {
        int at = 0;
        if (order.TryGetValue(panel, out var children))
            for (int i = children.IndexOf(element) - 1; i >= 0; i--)
                if (panel.Children.IndexOf(children[i]) is >= 0 and var before) { at = before + 1; break; }
        panel.Children.Insert(at, element);
    }

    static bool IsInside(Mux.DependencyObject? o, object owner)
    {
        for (var d = o; d != null; d = (d as Mux.FrameworkElement)?.Parent ?? Mux.Media.VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, owner)) return true;
        return false;
    }

    static void Connect(Entry entry)
    {
        if (Ccw.QueryInterface(entry.Component, Iids.UI_Xaml_Markup_IComponentConnector, out var connector) < 0)
        {
            Ccw.ComRelease(entry.Component);
            return;
        }
        foreach (var (id, o) in entry.Objects.OrderBy(p => p.Key))
        {
            var wrapper = Shim.For(o);
            var p = Ccw.Get(wrapper);
            int hr = UI_Xaml_Markup_IComponentConnector_Call.Connect(connector, id, p);
            int hb = entry.Bindings != IntPtr.Zero ? UI_Xaml_Markup_IComponentConnector_Call.Connect(entry.Bindings, id, p) : 0;
            Ccw.Log($"x:Load {entry.Name}: Connect {id} ({wrapper.RuntimeClassName}): {hr:x8}" + (entry.Bindings != IntPtr.Zero ? $", bindings {hb:x8}" : ""));
            Ccw.ComRelease(p);
        }
        Ccw.ComRelease(connector);
        if (entry.Bindings != IntPtr.Zero) Ccw.ComRelease(entry.Bindings);
        Ccw.ComRelease(entry.Component);
    }
}
