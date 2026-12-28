// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Application.LoadComponent for compiled XAML: the page's XBF is turned back into XAML text by XbfKit (MIT,
// github.com/0x5bfa/XbfKit), connection IDs are noted and removed, Uno's XamlReader builds the content, and the
// application's generated IComponentConnector.Connect receives each connected element (x:Name fields, event handlers).
// The XBF comes from the package's resources.pri (ms-appx:///Dir/Page.xaml is the resource Files/Dir/Page.xbf, embedded
// data or a path), read with PriFormat (Apache-2.0, ../PriFormat); a loose <package root>\Dir\Page.xbf is the fallback.
// Limits: the first candidate is taken (no qualifier matching; XAML pages normally have one); only the root's content
// is loaded (the root's own properties and resources are logged and skipped).
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;
using UnoControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

public static unsafe partial class XbfLoader
{
    static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static int Load(IntPtr component, IntPtr uri)
    {
        var location = UriText(uri);
        var target = Ccw.Unwrap(component);
        Ccw.Log($"LoadComponent {location} into {target?.RuntimeClassName ?? "an unknown object"}");
        const string scheme = "ms-appx:///";
        if (!location.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) { Ccw.Log($"unsupported location {location}"); return unchecked((int)0x80070057); }
        /* the URI's path as a file name: escapes undone (My%20Page.xaml), no query or fragment */
        var named = location[scheme.Length..];
        if (named.IndexOfAny(['?', '#']) is var cut and >= 0) named = named[..cut];
        var relative = Path.ChangeExtension(Uri.UnescapeDataString(named), ".xbf");
        var xbf = ReadXbf(relative);
        if (xbf == null) return unchecked((int)0x80070002);
        var top = Decompile(xbf).Root!;
        RelativePictures(top, FolderOf(named));
        if (Ccw.Calls) File.WriteAllText(Path.Combine(Path.GetTempPath(), "xamlshim-" + Path.GetFileNameWithoutExtension(relative) + ".xaml"), top.ToString());
        return LoadRoot(top, target, component, relative, named);
    }

    /* the file's root into the application's object; named: the file's name in the package, relative: that of its compiled form */
    internal static int LoadRoot(XElement top, ShimObject? target, IntPtr component, string relative, string named)
    {
        /* a dictionary with code of its own (<ResourceDictionary x:Class="App.Templates">): its entries go into the application's object */
        if (top.Name.LocalName == "ResourceDictionary" && target is ShimObject { UnoObject: Mux.ResourceDictionary into })
        {
            var what = Path.GetFileNameWithoutExtension(relative);
            var layouts = NamedTemplates(top);
            var connects = MarkDictionary(top, relative) || layouts.Count > 0;    /* before the files it merges come in, whose ids are not this class's */
            InlineMerged(top, PackageFiles(), 0, what, removeMissing: false, FolderOf(named));
            if (connects) XamlConnection.Register(relative, component);
            Mux.ResourceDictionary loaded;
            var own = XamlConnection.Begin();
            try { loaded = BuildDictionary(top, top.Elements().Select(e => new XElement(e)).ToList(), what); }
            finally { own.Dispose(); }
            /* what is built already; the elements of the templates connect when they are built */
            foreach (var (id, o) in own.Objects) if (o is Mux.DependencyObject d) XamlConnection.ConnectLate(relative, id, d);
            ConnectNamed(component, layouts, loaded);
            foreach (var kv in loaded) into[kv.Key] = kv.Value;
            foreach (var kv in loaded.ThemeDictionaries) into.ThemeDictionaries[kv.Key] = kv.Value;
            foreach (var m in loaded.MergedDictionaries.ToList()) { loaded.MergedDictionaries.Remove(m); into.MergedDictionaries.Add(m); }
            Ccw.Log($"{what}: {into.Count} entries, {into.MergedDictionaries.Count} merged, into the application's dictionary");
            return 0;
        }

        /* x:Load="False": built, then held back until FindName (DeferredLoad) */
        var deferred = DeferredLoad.Collect(top);

        /* connection IDs: named elements keep their names, others get one */
        var connections = new List<(string Name, int Id)>();
        /* the elements of a <ControlTemplate> with an id of its own (it has x:Bind) */
        foreach (var e in top.Descendants().Where(e => e.Attribute(X + "ConnectionId") != null))
            if (e.Ancestors().FirstOrDefault(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) && !a.Name.LocalName.Contains('.')) is { Name.LocalName: "ControlTemplate" } template &&
                template.Attribute(X + "ConnectionId") is { } templateId)
                e.SetAttributeValue(shimNamespace + "XamlConnection.Template", templateId.Value);
        foreach (var e in top.Descendants())
        {
            var id = e.Attribute(X + "ConnectionId");
            if (id == null) continue;
            var n = e.Attribute(X + "Name")?.Value;
            if (n == null) { n = "__connection" + id.Value; e.SetAttributeValue(X + "Name", n); }
            connections.Add((n, int.Parse(id.Value, System.Globalization.CultureInfo.InvariantCulture)));
            /* the file, so that an element a template builds later (outside this load) finds its component */
            if (NativeControls.ApplicationType(e.Name.Namespace, e.Name.LocalName) is { } own && typeof(NativeStandInObject).IsAssignableFrom(NativeControls.StandIn(own)))
                e.SetAttributeValue(nameof(NativeStandInObject.WexConnection), id.Value);
            else
            {
                e.SetAttributeValue(shimNamespace + "XamlConnection.Host", relative);
                e.SetAttributeValue(shimNamespace + "XamlConnection.Id", id.Value);
            }
            id.Remove();
        }
        int? rootConnection = null;
        if (top.Attribute(X + "ConnectionId") is XAttribute rootId)
        {
            rootConnection = int.Parse(rootId.Value, System.Globalization.CultureInfo.InvariantCulture);
            rootId.Remove();
        }

        var content = top.Elements().Where(e => !e.Name.LocalName.Contains('.')).ToList();
        if (target is not UI_Xaml_DependencyObject shim)
        {
            Ccw.Log($"nothing loaded ({content.Count} content elements)");
            return 0;
        }
        /* a root without content of its own (<local:SlotBase x:Class="App.Slot" ... Tag="{x:Bind ...}"/>) still has attributes,
         * resources, handlers and bindings; its code sets the content later */
        if (content.Count == 0) Ccw.Log("no content elements: only the root is loaded");
        /* a panel (Windows Terminal's TitlebarControl is a Grid): its children are read together, in one name scope, and moved */
        var panel = shim.UnoObject as UnoControls.Panel;
        if (content.Count > 1 && panel == null) Ccw.Log($"{content.Count} content elements: only the first is loaded");
        if (shim.UnoObject is { } self) NativeControls.WhileLoading(self, component, () => ApplyRootAttributes(top, self));
        /* the connected objects of the root's resources and of its content (a menu flyout in the resources) */
        var scope = XamlConnection.Begin();
        var connected = scope.Objects;
        Mux.UIElement? built = null;
        try
        {
            /* the root's own resources (<Page.Resources>): the element's Resources, before its content is read, so
             * that the content's resources and the application's code (x:Bind converters) find them */
            if (top.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)) is { } resources &&
                shim.UnoObject is Mux.FrameworkElement owner)
            {
                /* <UserControl.Resources><ResourceDictionary Source="ms-appx:///Library/Resources/Brushes.xaml"/>, also merged */
                if (resources.Descendants().Any(d => d.Name.LocalName == "ResourceDictionary" && d.Attribute("Source") != null))
                    InlineMerged(resources, PackageFiles(), 0, Path.GetFileNameWithoutExtension(relative), removeMissing: false, FolderOf(named));
                var entries = resources.Elements().Select(e => new XElement(e)).ToList();
                using var page = RootBinding.Begin(owner);      /* a CollectionViewSource bound to the page's data context */
                if (entries.Count > 0) owner.Resources = BuildDictionary(top, entries, Path.GetFileNameWithoutExtension(relative));
            }

            ApplyRootPropertyElements(top, shim.UnoObject);

            /* a dictionary with a Source in the resources of an element inside the page (<AppBarButton.Resources>) */
            foreach (var e in content)
                if (e.Descendants().Any(d => d.Name.LocalName == "ResourceDictionary" && d.Attribute("Source") != null))
                    InlineMerged(e, PackageFiles(), 0, Path.GetFileNameWithoutExtension(relative), removeMissing: false, FolderOf(named));

            if (content.Count > 0)
            {
                var element = Prepared(panel == null ? content[0] : new XElement(presentation + "Grid", content.Select(e => new XElement(e))), top);
                using (var setters = SetterTargets.Begin())
                using (RootBinding.Begin(shim.UnoObject))
                {
                    built = (Mux.UIElement)Mux.Markup.XamlReader.Load(element.ToString());
                    setters.Join(top.Attribute(X + "Name")?.Value, shim.UnoObject,
                                 (top.Attribute(X + "Class")?.Value ?? Path.GetFileNameWithoutExtension(relative)).Split('.').Last(), deferred.Select(d => d.Name));
                }
            }
        }
        finally { scope.Dispose(); }

        if (built != null) switch (shim.UnoObject)
        {
        case UnoControls.UserControl user: user.Content = built; break;
        case UnoControls.ContentControl control: control.Content = built; break;
        case UnoControls.ContentPresenter presenter: presenter.Content = built; break;
        case UnoControls.Panel:
            MoveChildren((UnoControls.Panel)built, panel!);
            built = panel!;
            break;
        default: Ccw.Log($"cannot set the content of {shim.UnoObject?.GetType().Name}"); return 0;
        }
        if (deferred.Count > 0 && built != null) DeferredLoad.Detach(deferred, built, shim.UnoObject, component, connected);

        if (connections.Count == 0 && rootConnection == null) return 0;
        XamlConnection.Register(relative, component);
        if (Ccw.QueryInterface(component, Iids.UI_Xaml_Markup_IComponentConnector, out var connector) < 0)
        {
            Ccw.Log("the component has no IComponentConnector");
            return 0;
        }

        /* x:Bind: the root's binding connector (IComponentConnector2.GetBindingConnector) also receives every
         * connected element; the root itself is connected too (its own event handlers, the bindings' Loading) */
        IntPtr bindings = IntPtr.Zero;
        if (rootConnection is { } root)
        {
            if (Ccw.QueryInterface(component, Iids.UI_Xaml_Markup_IComponentConnector2, out var connector2) >= 0)
            {
                int hb = UI_Xaml_Markup_IComponentConnector2_Call.GetBindingConnector(connector2, root, component, &bindings);
                Ccw.ComRelease(connector2);
                Ccw.Log($"GetBindingConnector {root}: {hb:x8}, {(bindings != IntPtr.Zero ? "bindings" : "none")}");
                if (hb < 0) bindings = IntPtr.Zero;
            }
            int hr = UI_Xaml_Markup_IComponentConnector_Call.Connect(connector, root, component);
            /* and to the bindings, which hold it when the root has bound properties of its own */
            int hc = bindings != IntPtr.Zero ? UI_Xaml_Markup_IComponentConnector_Call.Connect(bindings, root, component) : 0;
            Ccw.Log($"Connect {root} (root): {hr:x8}" + (bindings != IntPtr.Zero ? $", bindings {hc:x8}" : ""));
        }
        DeferredLoad.SetBindings(deferred, bindings);
        foreach (var (n, id) in connections)
        {
            if (DeferredLoad.IsDeferred(deferred, id)) continue;
            /* recorded while built, in the visual tree, or a named entry of the root's resources (a storyboard) */
            var found = connected.TryGetValue(id, out var o) ? o : (built as Mux.FrameworkElement)?.FindName(n);
            if (found == null && shim.UnoObject is Mux.FrameworkElement rootElement && rootElement.Resources.TryGetValue(n, out var r)) found = r;
            if (found == null) { Ccw.Log($"connection {id}: {n} not found"); continue; }
            /* a connected setter (x:ConnectionId, an x:Bind target) keeps a mutable Value after its style is sealed */
            if (found is Mux.Setter connectedSetter) MutableSetters.Add(connectedSetter, shim.UnoObject as Mux.FrameworkElement);
            var p = NativeOf(found, out var className);
            int hr = UI_Xaml_Markup_IComponentConnector_Call.Connect(connector, id, p);
            int hb = bindings != IntPtr.Zero ? UI_Xaml_Markup_IComponentConnector_Call.Connect(bindings, id, p) : 0;
            Ccw.Log($"Connect {id} {n} ({className}): {hr:x8}" + (bindings != IntPtr.Zero ? $", bindings {hb:x8}" : ""));
            Ccw.ComRelease(p);
        }
        if (bindings != IntPtr.Zero) Ccw.ComRelease(bindings);
        Ccw.ComRelease(connector);
        return 0;
    }

    /* the root element's own properties (<UserControl Height="32">): set on the component's Uno object, the text
     * converted by Uno's XamlBindingHelper; {StaticResource X} and {ThemeResource X} from the resources; other
     * markup extensions and attached properties are logged and left out */
    static void ApplyRootAttributes(XElement top, object? target)
    {
        if (target == null) return;
        /* x:Name of the root (NumberPad's ControlRoot): the content refers to it ({Binding ElementName=ControlRoot}) */
        if (top.Attribute(X + "Name")?.Value is { Length: > 0 } rootName && target is Mux.FrameworkElement named && string.IsNullOrEmpty(named.Name))
            named.Name = rootName;
        if (top.Attributes().Any(a => a.Name.LocalName == MicaFallback.Attribute && string.Equals(a.Value.Trim(), "True", StringComparison.OrdinalIgnoreCase)))
            MicaFallback.Apply(target);
        foreach (var a in top.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None))
        {
            var name = a.Name.LocalName;
            var property = name.Contains('.') ? null :
                target.GetType().GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (property == null || !property.CanWrite) { Ccw.Log($"root attribute {name}: left out"); continue; }
            try
            {
                object? value;
                var text = a.Value.Trim();
                if (text.StartsWith('{'))
                {
                    var parts = text.Trim('{', '}').Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 2 || (parts[0] != "StaticResource" && parts[0] != "ThemeResource"))
                    { Ccw.Log($"root attribute {name}={text}: left out"); continue; }
                    value = Find((Mux.ResourceDictionary?)(target as Mux.FrameworkElement)?.Resources ?? new Mux.ResourceDictionary(), parts[1].Trim());
                }
                else value = Mux.Markup.XamlBindingHelper.ConvertValue(property.PropertyType, text);
                property.SetValue(target, value);
            }
            catch (Exception e) { Ccw.Log($"root attribute {name}={a.Value}: {FirstLine(e)}"); }
        }
    }

    /* an element of a compiled file as Uno's reader takes it, with the namespaces of the file's root */
    static XElement Prepared(XElement source, XElement top)
    {
        var element = new XElement(source);
        foreach (var ns in top.Attributes().Where(a => a.IsNamespaceDeclaration)) element.SetAttributeValue(ns.Name, ns.Value);
        ResolveConditionalNamespaces(element);
        ContainCommandBarContent(element);
        ContentTemplateBindings(element);
        RelativeSourceBindings(element);
        TemplateKeyFrames.Rewrite(element, shimNamespace);
        TemplateBrushes.Rewrite(element, shimNamespace);
        ClipBinding.Rewrite(element, shimNamespace);
        ShimClass.Rewrite(element, shimNamespace);
        MapPackageUris(element);
        UnclampEllipsisIcons(element);
        NativeControls.Prepare(element);
        QualifyTargetTypes(element);
        QualifyAttachedSetters(element);
        AliasResources(element);
        if (top.Attribute(X + "Name")?.Value is { Length: > 0 } rootName) RootBinding.Rewrite(element, rootName, shimNamespace);
        BindingAttributes(element);
        SourceBinding.Rewrite(element, shimNamespace);
        SetterTargets.Rewrite(element, shimNamespace);
        return element;
    }

    /* An element that is no ICommandBarElement (a CheckBox) is put into an AppBarElementContainer when the XAML has it among the
     * commands of a command bar; Uno's collection refuses it. */
    internal static void ContainCommandBarContent(XElement root)
    {
        foreach (var bar in root.DescendantsAndSelf().Where(e => e.Name.Namespace == presentation && (e.Name.LocalName is "CommandBar" ||
                     e.Name.LocalName.EndsWith(".PrimaryCommands", StringComparison.Ordinal) || e.Name.LocalName.EndsWith(".SecondaryCommands", StringComparison.Ordinal))).ToList())
            foreach (var e in bar.Elements().Where(e => e.Name.Namespace == presentation && !e.Name.LocalName.Contains('.')).ToList())
                if (UnoType(e.Name.LocalName) is { } type && typeof(Mux.FrameworkElement).IsAssignableFrom(type) && !typeof(UnoControls.ICommandBarElement).IsAssignableFrom(type))
                    e.ReplaceWith(new XElement(presentation + "AppBarElementContainer", new XElement(e)));
    }

    internal static void MoveChildren(UnoControls.Panel from, UnoControls.Panel to)
    {
        while (from.Children.Count > 0)
        {
            var child = from.Children[0];
            from.Children.RemoveAt(0);
            to.Children.Add(child);
        }
    }

    /* for the self-test: what a file with this root does to an element that is the root, without connections */
    internal static void ApplyRootForTest(XElement top, UnoControls.Panel target)
    {
        ApplyRootAttributes(top, target);
        ApplyRootPropertyElements(top, target);
        var children = top.Elements().Where(e => !e.Name.LocalName.Contains('.')).Select(e => new XElement(e));
        MoveChildren((UnoControls.Panel)Mux.Markup.XamlReader.Load(Prepared(new XElement(presentation + "Grid", children), top).ToString()), target);
    }

    /* the root's property elements of one object (<UserControl.RenderTransform><ScaleTransform x:Name=.../>): the object
     * is read on its own and set on the root, inside the load's connection scope so that its connection ID is found
     * (Snipping Tool's crop handles rotate their CornerTransform when loaded). The objects of a list the root has already
     * (<Grid.ColumnDefinitions>) are added to it. Resources are read separately; of the attached properties only the application's
     * lists are taken (<i:Interaction.Behaviors>, AttachedLists). */
    static void ApplyRootPropertyElements(XElement top, object? target)
    {
        if (target == null) return;
        if (target is Mux.DependencyObject attachedTo && AttachedLists.OfRoot(top, NativeControls.IsCollectionMember) is { } lists)
        {
            try
            {
                using var binding = RootBinding.Begin(target);
                AttachedLists.SetValue(attachedTo, (AttachedListSet)Mux.Markup.XamlReader.Load(Prepared(lists, top).ToString()));
            }
            catch (Exception e) { Ccw.Log($"attached lists of the root: {FirstLine(e)}{(e.InnerException is { } inner ? ": " + FirstLine(inner) : "")}"); }
        }
        var prefix = top.Name.LocalName + ".";
        foreach (var p in top.Elements().Where(e => e.Name.LocalName.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var name = p.Name.LocalName[prefix.Length..];
            if (name == "Resources") continue;
            var children = p.Elements().ToList();
            var property = name.Contains('.') ? null :
                target.GetType().GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            /* a list: its ICollection<T>.Add */
            var list = property == null ? null : property.PropertyType.GetInterfaces().Append(property.PropertyType)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>));
            if (list != null && property!.GetValue(target) is { } items)
            {
                int added = 0;
                using var binding = RootBinding.Begin(target);
                foreach (var child in children)
                    try { list.GetMethod("Add")!.Invoke(items, [Mux.Markup.XamlReader.Load(Prepared(child, top).ToString())]); added++; }
                    catch (Exception e) { Ccw.Log($"root property element {name}: {FirstLine(e)}{(e.InnerException is { } inner ? ": " + FirstLine(inner) : "")}"); }
                if (Ccw.Calls) Ccw.Log($"root property element {name}: {added} of {children.Count} objects");
                continue;
            }
            if (property == null || !property.CanWrite || children.Count != 1)
            {
                Ccw.Log($"root property element {name} ({children.Count} objects): left out");
                continue;
            }
            try
            {
                using var binding = RootBinding.Begin(target);
                property.SetValue(target, Mux.Markup.XamlReader.Load(Prepared(children[0], top).ToString()));
                if (Ccw.Calls) Ccw.Log($"root property element {name}: {property.GetValue(target)?.GetType().Name}");
            }
            catch (Exception e) { Ccw.Log($"root property element {name}: {FirstLine(e)}{(e.InnerException is { } inner ? ": " + FirstLine(inner) : "")}"); }
        }
    }

    /* the compiled XAML <relative> (Dir/Page.xbf) of the package: from resources.pri, else a loose file; null if none */
    static byte[]? ReadXbf(string relative)
    {
        var root = Path.GetDirectoryName(Environment.ProcessPath) ?? ".";
        /* a resources.pri that cannot be read leaves the loose file */
        try { if (FromPri(root, relative) is { } xbf) return xbf; }
        catch (Exception e) { Ccw.Log($"resources.pri: {e.Message}"); }
        var path = Path.Combine(root, relative.Replace('/', '\\'));
        if (!File.Exists(path)) { Ccw.Log($"no Files/{relative} in resources.pri and no {path}"); return null; }
        Ccw.Log($"XBF from {path}");
        return File.ReadAllBytes(path);
    }

    /* every compiled XAML file of the package: those of its resources.pri (first candidate of each), then the loose ones
     * under the program's directory (Snipping Tool ships its pages as files), named \Files\Dir\Page.xbf alike; as
     * decompiled documents */
    public static IEnumerable<(string Name, XDocument Document)> AllXbf()
    {
        var root = Path.GetDirectoryName(Environment.ProcessPath) ?? ".";
        var found = new List<(string Name, byte[] Bytes)>();
        AddFromPri(root, found);
        var known = new HashSet<string>(found.Select(f => f.Name[(f.Name.IndexOf("\\Files\\", StringComparison.OrdinalIgnoreCase) + 7)..]),
                                         StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> loose = [];
        try { loose = Directory.EnumerateFiles(root, "*.xbf", SearchOption.AllDirectories).ToList(); }
        catch (Exception e) { Ccw.Log($"loose XBF under {root}: {FirstLine(e)}"); }
        foreach (var path in loose)
        {
            var relative = Path.GetRelativePath(root, path);
            if (!known.Add(relative)) continue;
            try { found.Add(("\\Files\\" + relative, File.ReadAllBytes(path))); }
            catch (Exception e) { Ccw.Log($"XBF {path}: {FirstLine(e)}"); }
        }
        foreach (var (name, bytes) in found)
        {
            XDocument? doc = null;
            try { doc = Decompile(bytes); }
            catch (Exception e) { Ccw.Log($"XBF {name}: {FirstLine(e)}"); }
            if (doc?.Root != null) RelativePictures(doc.Root, FolderOf(name));
            if (doc != null) yield return (name, doc);
        }
    }

    /* the same list, kept while something still uses it: reading a package takes long, and a page can load many controls. The
     * documents are copied where they are used (CompiledSource). */
    static List<(string Name, XDocument Document)> PackageFiles()
    {
        lock (packageFiles)
        {
            if (packageFiles.TryGetTarget(out var files)) return files;
            packageFiles.SetTarget(files = AllXbf().ToList());
            return files;
        }
    }

    static readonly WeakReference<List<(string Name, XDocument Document)>> packageFiles = new(null!);

    static void AddFromPri(string root, List<(string Name, byte[] Bytes)> found)
    {
        var pri = Path.Combine(root, "resources.pri");
        if (!File.Exists(pri)) return;
        using (var stream = File.OpenRead(pri))
        {
            var file = PriFormat.PriFile.Parse(stream);
            foreach (var map in file.Sections.OfType<PriFormat.ResourceMapSection>())
                foreach (var set in map.CandidateSets.Values)
                {
                    var item = file.GetResourceMapItemByRef(set.ResourceMapItem);
                    if (!item.FullName.Contains("\\Files\\", StringComparison.OrdinalIgnoreCase) ||
                        !item.FullName.EndsWith(".xbf", StringComparison.OrdinalIgnoreCase)) continue;
                    var candidate = set.Candidates.Count > 0 ? set.Candidates[0] : null;
                    if (candidate == null || candidate.Type != PriFormat.ResourceValueType.EmbeddedData) continue;
                    var span = candidate.Data ?? (candidate.DataItem is { } r ? file.GetDataItemByRef(r) : null);
                    if (span is not { } s) continue;
                    var bytes = new byte[s.Length];
                    stream.Position = s.Offset;
                    stream.ReadExactly(bytes);
                    found.Add((item.FullName, bytes));
                }
        }
    }

    internal static XDocument Decompile(byte[] xbf)
    {
        using var stream = new MemoryStream(xbf);
        var doc = XDocument.Parse(XbfKit.XbfDecompiler.Decompile(stream, XbfKit.XbfDialect.WUX,
                                                                 new XbfKit.XbfDecompilationOptions { IncludeConnectionIds = true }));
        if (doc.Root != null)
        {
            XamlUid.Apply(doc.Root);
            WinUi2.Mark(doc.Root, shimNamespace);
            InheritedMembers.Rewrite(doc.Root, NativeControls.OwnBases);
            NullValues(doc.Root);
            MarkupShapes.Rewrite(doc.Root);
            TextValues(doc.Root);
            StandInControls(doc.Root);
            OwnPanels(doc.Root);
        }
        return doc;
    }

    /* XbfKit writes a structure or enumeration value of a property element as an object element with text
     * (<Setter.Value><Thickness>12,0,12,0</Thickness></Setter.Value>, <Visibility>Collapsed</Visibility>), which Uno's
     * reader refuses ("does not support direct content"): the property becomes the attribute Value="12,0,12,0"
     * (Owner.Property="..." for an attached one), as the XAML is */
    static void TextValues(XElement root)
    {
        foreach (var v in root.Descendants().Where(e => e.Name.Namespace == presentation && !e.HasElements && !e.HasAttributes &&
                                                        !e.Name.LocalName.Contains('.') && e.Value.Length > 0).ToList())
        {
            var property = v.Parent;
            var owner = property?.Parent;
            var dot = property?.Name.LocalName.IndexOf('.') ?? -1;
            if (property == null || owner == null || dot < 0 || property.Elements().Count() != 1) continue;
            if (UnoType(v.Name.LocalName) is not { IsValueType: true }) continue;
            var ownerType = property.Name.LocalName[..dot];
            var name = property.Name.LocalName[(dot + 1)..];
            XName attribute = ownerType == owner.Name.LocalName ? name :
                property.Name.Namespace == owner.GetDefaultNamespace() ? property.Name.LocalName : property.Name;
            if (owner.Attribute(attribute) != null) continue;
            owner.SetAttributeValue(attribute, v.Value.Trim());
            property.Remove();
        }

        /* the same check refuses a keyed enumeration value in a template (<Visibility x:Key="ColorRectangleVisibility">
         * Collapsed</Visibility>): it is kept as its text, which Uno converts to the property's type where the resource is used */
        foreach (var v in root.Descendants().Where(e => e.Name.Namespace == presentation && !e.HasElements && e.Attribute(X + "Key") != null &&
                                                        e.Value.Trim().Length > 0 && UnoType(e.Name.LocalName) is { IsEnum: true } &&
                                                        e.Ancestors().Any(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal))).ToList())
        {
            v.Name = X + "String";
            v.Value = v.Value.Trim();
        }

        /* in a template, Uno's reader checks the content before building it and refuses the text of a keyed
         * <Thickness x:Key="AppBarButtonInnerBorderMargin">5,5,5,5</Thickness> in an element's resources (which it would
         * build): the thickness is written by its sides, Left="5" Top="5" Right="5" Bottom="5" */
        foreach (var t in root.Descendants(presentation + "Thickness").Where(e => !e.HasElements && e.Attribute(X + "Key") != null &&
                                                                                 e.Ancestors().Any(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal))).ToList())
        {
            var parts = t.Value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
            var c = System.Globalization.CultureInfo.InvariantCulture;
            if (parts.Length is not (1 or 2 or 4) || !parts.All(p => double.TryParse(p, System.Globalization.NumberStyles.Float, c, out _))) continue;
            string[] sides = parts.Length switch
            {
                1 => [parts[0], parts[0], parts[0], parts[0]],
                2 => [parts[0], parts[1], parts[0], parts[1]],
                _ => parts,
            };
            t.Value = "";
            t.SetAttributeValue("Left", sides[0]);
            t.SetAttributeValue("Top", sides[1]);
            t.SetAttributeValue("Right", sides[2]);
            t.SetAttributeValue("Bottom", sides[3]);
        }
    }

    /* XamlShim's own classes for controls Uno does not have (InkControls.cs): Uno's reader looks for a type of the
     * presentation namespace in its own assemblies only, so their elements (<InkToolbar>, <InkToolbar.Children>) and
     * the styles' TargetType="InkToolbarEraserButton" name them by their CLR namespace */
    static readonly XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    static readonly XNamespace standInNamespace = "using:Microsoft.UI.Xaml.Controls";
    static readonly HashSet<string> standIns = typeof(Microsoft.UI.Xaml.Controls.InkCanvas).Assembly.GetTypes()
        .Where(t => t.Namespace == "Microsoft.UI.Xaml.Controls" && t.IsPublic && typeof(Mux.UIElement).IsAssignableFrom(t))
        .Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

    static void StandInControls(XElement root)
    {
        foreach (var e in root.DescendantsAndSelf())
        {
            if (e.Name.Namespace == presentation && standIns.Contains(e.Name.LocalName.Split('.')[0]))
                e.Name = standInNamespace + e.Name.LocalName;
            if (e.Attribute("TargetType") is { } target && standIns.Contains(target.Value))
            {
                e.SetAttributeValue(XNamespace.Xmlns + "wexstandin", standInNamespace.NamespaceName);
                target.Value = "wexstandin:" + target.Value;
            }
        }
    }

    /* panels of XamlShim's own for classes Uno has without a layout (WrapGridPanel.cs): the element, its property
     * elements and a style's TargetType name ours */
    static readonly Dictionary<string, string> ownPanels = new(StringComparer.Ordinal) { ["ItemsWrapGrid"] = nameof(WrapGridPanel) };

    static void OwnPanels(XElement root)
    {
        foreach (var e in root.DescendantsAndSelf())
        {
            var parts = e.Name.LocalName.Split('.', 2);
            if (e.Name.Namespace == presentation && ownPanels.TryGetValue(parts[0], out var own))
                e.Name = shimNamespace + (parts.Length > 1 ? own + "." + parts[1] : own);
            if (e.Attribute("TargetType") is { } target && ownPanels.TryGetValue(target.Value, out var ours))
            {
                e.SetAttributeValue(XNamespace.Xmlns + "wexpanel", shimNamespace.NamespaceName);
                target.Value = "wexpanel:" + ours;
            }
        }
    }

    /* XbfKit writes {x:Null} as an element of the presentation namespace (<CommandBar.Background><NullExtension />
     * </CommandBar.Background>, <Setter.Value><NullExtension /></Setter.Value>), a type Uno does not know: the property
     * becomes the attribute Background="{x:Null}" (Owner.Property="{x:Null}" for an attached one) */
    static void NullValues(XElement root)
    {
        foreach (var n in root.Descendants().Where(e => e.Name.LocalName == "NullExtension").ToList())
        {
            var property = n.Parent;
            var owner = property?.Parent;
            var dot = property?.Name.LocalName.IndexOf('.') ?? -1;
            if (property == null || owner == null || dot < 0 || property.Elements().Count() != 1)
            {
                n.ReplaceWith(new XElement(X + "Null"));
                continue;
            }
            var ownerType = property.Name.LocalName[..dot];
            var name = property.Name.LocalName[(dot + 1)..];
            /* Transitions="{x:Null}": Uno's reader adds the null to a new collection and fails; no collection is what null
             * means (only ItemContainerTransitions has default transitions, which then stay) */
            if (name.EndsWith("Transitions", StringComparison.Ordinal))
            {
                property.Remove();
                continue;
            }
            /* an attached property of the presentation namespace is written unqualified, as the XAML is */
            XName attribute = ownerType == owner.Name.LocalName ? name :
                property.Name.Namespace == owner.GetDefaultNamespace() ? property.Name.LocalName : property.Name;
            owner.SetAttributeValue(attribute, "{x:Null}");
            property.Remove();
        }
    }

    /* Application.Resources of the package's App.xaml (App.xbf), which the framework loads after App is constructed and
     * before OnLaunched. Whole if Uno's XamlReader takes it; otherwise entry by entry (merged dictionaries, theme
     * dictionaries, keyed resources), each one that fails logged and left out. */
    public static Mux.ResourceDictionary LoadApplicationResources()
    {
        var top = (ReadXbf("App.xbf") is { } xbf ? Decompile(xbf).Root : null) ?? LooseApplicationXaml();
        if (top == null) return new Mux.ResourceDictionary();
        /* merged dictionaries of the package's own files: Uno cannot open ms-appx: sources of a WinRT package */
        InlineMerged(top, AllXbf().ToList(), 0, "application resources", removeMissing: false);
        if (Ccw.Calls) File.WriteAllText(Path.Combine(Path.GetTempPath(), "xamlshim-App.xaml"), top.ToString());
        /* XbfKit writes Application.Resources as the root's content (no property element); either form is taken */
        var property = top.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal));
        var children = (property ?? top).Elements().Where(e => property != null || !e.Name.LocalName.Contains('.')).ToList();
        if (children.Count == 0) { Ccw.Log("App.xaml has no Application.Resources"); return new Mux.ResourceDictionary(); }
        var resources = BuildDictionary(top, children, "application");
        AddGenericDictionaries(resources);
        return resources;
    }

    /* A TargetType="local:Type" whose prefix means another namespace at the root (two files with a prefix "local" of their own):
     * a prefix of the root for that namespace instead. */
    internal static void TargetTypePrefixes(XElement dict)
    {
        foreach (var target in dict.DescendantsAndSelf().Select(d => d.Attribute("TargetType")).OfType<XAttribute>().ToList())
        {
            var colon = target.Value.IndexOf(':');
            if (colon <= 0 || target.Value.StartsWith('{') || target.Parent!.GetNamespaceOfPrefix(target.Value[..colon]) is not { } meant ||
                dict.GetNamespaceOfPrefix(target.Value[..colon]) == meant) continue;
            var known = dict.Attributes().FirstOrDefault(a => a.IsNamespaceDeclaration && a.Name.LocalName != "xmlns" && a.Value == meant.NamespaceName)?.Name.LocalName;
            if (known == null)
            {
                for (var n = 2; dict.Attribute(XNamespace.Xmlns + (known = $"{target.Value[..colon]}{n}")) != null; n++) { }
                dict.SetAttributeValue(XNamespace.Xmlns + known, meant.NamespaceName);
            }
            target.Value = $"{known}:{target.Value[(colon + 1)..]}";
        }
    }

    /* the compiled file of a dictionary's Source: ms-appx:///Dir/File.xaml, or ms-appx://<name>/Dir/File.xaml (the package
     * named, as Snipping Tool writes it), is \Files\Dir\File.xbf; null if the package has none. A Source without a scheme
     * (the Store's "Light.xaml") is relative to the folder of the file it is in, with a leading slash to the package. */
    static XElement? CompiledSource(string source, List<(string Name, XDocument Document)> files, ref string folder)
    {
        const string scheme = "ms-appx://", resource = "ms-resource:///Files/";
        string path;
        if (source.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            var rest = source[scheme.Length..];
            var slash = rest.IndexOf('/');
            if (slash < 0) return null;
            path = rest[(slash + 1)..];
        }
        /* the resource itself (Windows Terminal): ms-resource:///Files/Dir/File.xaml */
        else if (source.StartsWith(resource, StringComparison.OrdinalIgnoreCase)) path = source[resource.Length..];
        else if (source.Contains(':')) return null;
        else
        {
            var parts = new List<string>(source.StartsWith('/') ? [] : folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
            foreach (var part in source.Split('/', StringSplitOptions.RemoveEmptyEntries))
                if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (part != ".") parts.Add(part);
            path = string.Join('/', parts);
        }
        if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) return null;
        folder = path[..(path.LastIndexOf('/') + 1)];
        var want = "\\Files\\" + path[..^5].Replace('/', '\\') + ".xbf";
        foreach (var (name, doc) in files)
            if (name.EndsWith(want, StringComparison.OrdinalIgnoreCase)) return new XElement(doc.Root!);
        return null;
    }

    /* the folder of a compiled file (\Files\WinStore.UX\Themes\Generic.xbf: WinStore.UX/Themes/) */
    static string FolderOf(string name)
    {
        var path = name.Replace('\\', '/').TrimStart('/');
        if (path.StartsWith("Files/", StringComparison.OrdinalIgnoreCase)) path = path[6..];
        return path[..(path.LastIndexOf('/') + 1)];
    }

    /* each merged ResourceDictionary Source="ms-appx:..." below e replaced by the compiled file's dictionary (nested ones too,
     * 8 levels at most); one without a compiled file is left for Uno, or removed. folder: where the file of e is, in the package. */
    internal static void InlineMerged(XElement e, List<(string Name, XDocument Document)> files, int depth, string what, bool removeMissing,
                                      string folder = "")
    {
        foreach (var m in e.DescendantsAndSelf().Where(d => d.Name.LocalName == "ResourceDictionary" && d.Attribute("Source") != null).ToList())
        {
            var source = m.Attribute("Source")!.Value;
            var inside = folder;
            var compiled = depth < 8 ? CompiledSource(source, files, ref inside) : null;
            if (compiled == null)
            {
                Ccw.Log($"{what}: no compiled file for {source}");
                if (removeMissing) m.Remove();
                continue;
            }
            InlineMerged(compiled, files, depth + 1, what, removeMissing, inside);
            /* the name is the reference's, not the file's: <ResourceDictionary x:Key="Light" Source="ms-appx:///Themes/Light.xaml"/> */
            if (m.Attribute(X + "Key") is { } key) compiled.SetAttributeValue(X + "Key", key.Value);
            m.ReplaceWith(compiled);
        }
    }

    /* App.xbf in a folder below the program's directory, as Snipping Tool has it (SnippingTool\SnippingToolUI\App.xbf):
     * the one whose root is an Application, the nearest if several; null if none */
    static XElement? LooseApplicationXaml()
    {
        var root = Path.GetDirectoryName(Environment.ProcessPath) ?? ".";
        List<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(root, "App.xbf", SearchOption.AllDirectories)
                                  .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) { Ccw.Log($"App.xbf under {root}: {FirstLine(e)}"); return null; }
        foreach (var path in candidates)
        {
            try
            {
                var top = Decompile(File.ReadAllBytes(path)).Root;
                if (top?.Name.LocalName != "Application") continue;
                Ccw.Log($"application XAML from {path}");
                return top;
            }
            catch (Exception e) { Ccw.Log($"XBF {path}: {FirstLine(e)}"); }
        }
        return null;
    }

    /* The default styles of the package's own controls (a library's Themes\Generic.xaml, compiled to Files\<Library>\Themes\Generic.xbf):
     * Windows finds them by the control's DefaultStyleKey, Uno by the implicit style of the control's type, so they are merged
     * into the application's resources. A dictionary merged by Source (ms-appx:///Library/Control/Control.xaml) is the
     * compiled file of that name, put in its place. */
    static void AddGenericDictionaries(Mux.ResourceDictionary resources)
    {
        var files = AllXbf().ToList();
        foreach (var (name, doc) in files)
        {
            if (!name.EndsWith("\\Themes\\Generic.xbf", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var top = new XElement(doc.Root!);
                InlineMerged(top, files, 0, "generic styles", removeMissing: true, FolderOf(name));
                var generic = BuildDictionary(top, new List<XElement> { top }, "generic " + name);
                resources.MergedDictionaries.Add(generic);
                /* the implicit styles of the controls' types are looked up in the application's own dictionary */
                void Copy(Mux.ResourceDictionary d)
                {
                    foreach (var m in d.MergedDictionaries) Copy(m);
                    Ccw.Log($"generic dictionary: {d.Count} entries, {d.MergedDictionaries.Count} merged: " + string.Join(", ", d.Keys.Select(k => k is Type kt ? "T:" + kt.Name : k?.ToString()).Take(40)));
                    foreach (var kv in d)
                    {
                        if (kv.Key is Type tk && kv.Value is Mux.Style st)
                            Ccw.Log($"generic style for {tk.FullName}: {st.Setters.Count} setters, based on {(st.BasedOn == null ? "nothing" : st.BasedOn.Setters.Count + " setters")}, target {st.TargetType}");
                        if (kv.Key is Type && kv.Value is Mux.Style && !resources.ContainsKey(kv.Key)) resources[kv.Key] = kv.Value;
                    }
                }
                Copy(generic);
            }
            catch (Exception e) { Ccw.Log($"generic styles {name}: {FirstLine(e)}"); }
        }
    }

    /* <XamlControlsResources><XamlControlsResources.MergedDictionaries><ResourceDictionary/>... (the Store): the same as a dictionary
     * that merges WinUI's and then those, which can be read one by one when Uno's reader refuses something in one of them */
    internal static void SplitControlsResources(XElement root)
    {
        foreach (var e in root.Descendants().Where(d => d.Name.LocalName == "XamlControlsResources" && d.HasElements).ToList())
        {
            var parts = e.Elements().ToList();
            foreach (var part in parts) part.Remove();
            var dictionary = new XElement(presentation + "ResourceDictionary");
            if (e.Attribute(X + "Key") is { } key) { dictionary.SetAttributeValue(key.Name, key.Value); key.Remove(); }
            var merged = new XElement(presentation + "ResourceDictionary.MergedDictionaries", new XElement(e));
            dictionary.Add(merged);
            foreach (var part in parts)
                if (part.Name.LocalName == "XamlControlsResources.MergedDictionaries") merged.Add(part.Elements());
                else if (part.Name.LocalName.StartsWith("XamlControlsResources.", StringComparison.Ordinal))
                    dictionary.Add(new XElement(presentation + ("ResourceDictionary" + part.Name.LocalName["XamlControlsResources".Length..]), part.Attributes(), part.Elements()));
                else dictionary.Add(part);
            e.ReplaceWith(dictionary);
        }
    }

    /* the connection ids of a dictionary with a class of its own (x:Bind in its templates: the text of Media Player's time displays), written
     * on its elements as a page's are; BuildDictionary takes x:ConnectionId away. True when there are any. */
    internal static bool MarkDictionary(XElement top, string file)
    {
        var any = false;
        foreach (var e in top.Descendants().Where(e => e.Attribute(X + "ConnectionId") != null).ToList())
        {
            if (e.Name.LocalName.EndsWith("Template", StringComparison.Ordinal)) continue;    /* the bindings of a template are asked for by its elements */
            if (NativeControls.ApplicationType(e.Name.Namespace, e.Name.LocalName) is { } own && typeof(NativeStandInObject).IsAssignableFrom(NativeControls.StandIn(own))) continue;
            if (e.Ancestors().FirstOrDefault(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) && !a.Name.LocalName.Contains('.')) is { Name.LocalName: "ControlTemplate" } template &&
                template.Attribute(X + "ConnectionId") is { } templateId)
                e.SetAttributeValue(shimNamespace + "XamlConnection.Template", templateId.Value);
            e.SetAttributeValue(shimNamespace + "XamlConnection.Host", file);
            e.SetAttributeValue(shimNamespace + "XamlConnection.Id", e.Attribute(X + "ConnectionId")!.Value);
            any = true;
        }
        return any;
    }

    /* the templates of a dictionary's class that have a name (<DataTemplate x:Key="PageLayout" x:Name="PageLayout">): the class has a field for
     * each, which its Connect fills; the application builds its pages from the fields and does not ask the dictionary for the keys */
    internal static List<(string Key, int Id)> NamedTemplates(XElement top) =>
        top.Elements().Where(e => e.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) && !e.Name.LocalName.Contains('.') &&
                                  e.Attribute(X + "Name") != null && e.Attribute(X + "ConnectionId") != null)
           .Select(e => ((e.Attribute(X + "Key") ?? e.Attribute(X + "Name"))!.Value,
                         int.Parse(e.Attribute(X + "ConnectionId")!.Value, System.Globalization.CultureInfo.InvariantCulture))).ToList();

    internal static void ConnectNamed(IntPtr component, List<(string Key, int Id)> named, Mux.ResourceDictionary loaded)
    {
        if (named.Count == 0) return;
        if (Ccw.QueryInterface(component, Iids.UI_Xaml_Markup_IComponentConnector, out var connector) < 0)
        {
            Ccw.Log($"{named.Count} named templates not connected: the dictionary's class has no IComponentConnector");
            return;
        }
        var failed = 0;
        foreach (var (key, id) in named)
        {
            if (!loaded.TryGetValue(key, out var o) || o == null) { Ccw.Log($"connection {id}: template {key} not found"); continue; }
            var p = NativeOf(o, out _);
            if (UI_Xaml_Markup_IComponentConnector_Call.Connect(connector, id, p) < 0) failed++;
            Ccw.ComRelease(p);
        }
        Ccw.ComRelease(connector);
        Ccw.Log($"{named.Count} named templates connected, {failed} refused");
    }

    /* the object as the application gets it (AddRef'd): one of the application's own type (a converter) is its native object */
    static IntPtr NativeOf(object o, out string className)
    {
        if (NativeControls.SeparateNative(o) is var native && native != IntPtr.Zero)
        {
            Ccw.ComAddRef(native);
            className = o.GetType().FullName ?? "native object";
            return native;
        }
        var wrapper = Shim.For(o);
        className = wrapper.RuntimeClassName;
        return Ccw.Get(wrapper);
    }

    /* a resource dictionary from the entries of a compiled XAML file's root (its X.Resources) */
    internal static Mux.ResourceDictionary BuildDictionary(XElement top, List<XElement> children, string what)
    {
        foreach (var e in children.SelectMany(c => c.DescendantsAndSelf())) e.Attribute(X + "ConnectionId")?.Remove();

        var dict = children.Count == 1 && children[0].Name.LocalName == "ResourceDictionary"
            ? new XElement(children[0])
            /* the root can be a class of the application (<ux:NavigationControl>), the dictionary is the framework's */
            : new XElement((top.Name.NamespaceName.StartsWith("using:", StringComparison.Ordinal) ? presentation : top.Name.Namespace) + "ResourceDictionary",
                           children.Select(c => new XElement(c)));
        /* an unprefixed declaration of another namespace cannot stand on it: those elements carry their own */
        var namespaces = top.Attributes().Where(a => a.IsNamespaceDeclaration &&
                                                     (a.Name.LocalName != "xmlns" || a.Value == dict.Name.NamespaceName)).ToList();
        foreach (var ns in namespaces) dict.SetAttributeValue(ns.Name, ns.Value);
        SplitControlsResources(dict);
        ResolveConditionalNamespaces(dict);
        HoistStyleResources(dict);
        ContentTemplateBindings(dict);
        BindingAttributes(dict);
        SourceBinding.Rewrite(dict, shimNamespace);
        RelativeSourceBindings(dict);
        TemplateKeyFrames.Rewrite(dict, shimNamespace);
        TemplateBrushes.Rewrite(dict, shimNamespace);
        ClipBinding.Rewrite(dict, shimNamespace);
        ShimClass.Rewrite(dict, shimNamespace);
        MapPackageUris(dict);
        UnclampEllipsisIcons(dict);
        NativeControls.Prepare(dict);
        QualifyTargetTypes(dict);
        QualifyAttachedSetters(dict);
        SetterTargets.RewriteTemplates(dict);
        /* Uno's reader resolves a Style's TargetType="local:Type" against the namespaces of the document's root; a file whose
         * merged dictionaries declare their own prefixes (the toolkit's Generic.xbf) fails as a whole ("x:Object is unknown")
         * and was loaded entry by entry, which resolves {ThemeResource} while each entry loads. The first declaration of a
         * prefix moves to the root. */
        foreach (var declaration in dict.Descendants().SelectMany(d => d.Attributes()).Where(a => a.IsNamespaceDeclaration &&
                                                                                                a.Name.LocalName != "xmlns").ToList())
            if (dict.Attribute(declaration.Name) == null) dict.SetAttributeValue(declaration.Name, declaration.Value);
        TargetTypePrefixes(dict);
        /* an entry loaded alone gets them too (the stand-in controls' wexstandin prefix is declared on each style) */
        namespaces = dict.Attributes().Where(a => a.IsNamespaceDeclaration).ToList();
        var deferred = TakeDeferred(dict);
        /* what is left is inside the templates: without it Uno drops the whole dictionary that has an alias */
        AliasResources(dict);
        try
        {
            var whole = (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load(dict.ToString());
            ApplyDeferred(whole, deferred);
            FixBasedOn(dict, whole, whole, what);
            Ccw.Log($"{what} resources: {whole.Count} entries, {whole.MergedDictionaries.Count} merged, {whole.ThemeDictionaries.Count} themes");
            return whole;
        }
        catch (Exception e)
        {
            Ccw.Log($"{what} resources as a whole: {FirstLine(e)}; loading them one by one");
            if (Ccw.Calls)
            {
                var text = e.ToString();
                Ccw.Log($"  {text[..Math.Min(text.Length, 1800)]}");
            }
            if (Ccw.Calls)
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "xamlshim-fail-" + new string(what.Where(char.IsLetterOrDigit).ToArray()) + ".xaml"), dict.ToString());
        }

        var result = new Mux.ResourceDictionary();
        Mux.ResourceDictionary LoadDictionary(XElement element)
        {
            var copy = new XElement(element);
            copy.Attribute(X + "Key")?.Remove();
            /* a prefix that its own file declares stays: two files can mean two namespaces by it */
            foreach (var ns in namespaces) if (copy.Attribute(ns.Name) == null) copy.SetAttributeValue(ns.Name, ns.Value);
            if (copy.Name.LocalName != "ResourceDictionary")
                copy = new XElement(dict.Name, namespaces.Select(a => new XAttribute(a)), new XElement(element));
            return (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load(copy.ToString());
        }
        /* a merged dictionary written inline (an inlined compiled file, Snipping Tool's Styles.xbf): whole, else entry by
         * entry like this one, so one entry Uno cannot read does not take the others with it */
        Mux.ResourceDictionary LoadMerged(XElement m)
        {
            /* a class of the application or XamlControlsResources: merged into a dictionary; as an entry of it, without a key, it would be lost */
            if (m.Name.LocalName != "ResourceDictionary")
                return (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load(new XElement(presentation + "ResourceDictionary", namespaces.Select(a => new XAttribute(a)),
                    new XElement(presentation + "ResourceDictionary.MergedDictionaries", new XElement(m))).ToString());
            try { return LoadDictionary(m); }
            catch (Exception) when (m.Name.LocalName == "ResourceDictionary" && m.Attribute("Source") == null && m.HasElements)
            {
                var wrap = new XElement(m);
                foreach (var ns in namespaces) if (wrap.Attribute(ns.Name) == null) wrap.SetAttributeValue(ns.Name, ns.Value);
                return BuildDictionary(wrap, [wrap], what + " merged");
            }
        }
        void Try(string entry, Action load)
        {
            try { load(); Ccw.Log($"{what} resource {entry}: loaded"); }
            catch (Exception e) { Ccw.Log($"{what} resource {entry}: {(Ccw.Calls ? e.ToString() : FirstLine(e))}"); }
        }
        foreach (var child in dict.Elements())
        {
            var local = child.Name.LocalName;
            if (local == "ResourceDictionary.MergedDictionaries")
                foreach (var m in child.Elements())
                    Try($"merged {m.Name.LocalName} {m.Attribute("Source")?.Value}", () => result.MergedDictionaries.Add(LoadMerged(m)));
            else if (local == "ResourceDictionary.ThemeDictionaries")
                foreach (var t in child.Elements())
                {
                    var key = t.Attribute(X + "Key")?.Value ?? "";
                    Try($"theme {key}", () => result.ThemeDictionaries[key] = LoadDictionary(t));
                }
            else
            {
                var key = child.Attribute(X + "Key")?.Value ?? child.Attribute("TargetType")?.Value ?? "";
                Try($"{local} {key}", () =>
                {
                    foreach (var kv in LoadDictionary(child)) result[kv.Key] = kv.Value;
                });
            }
        }
        ApplyDeferred(result, deferred);
        FixBasedOn(dict, result, result, what);
        Ccw.Log($"{what} resources: {result.Count} entries, {result.MergedDictionaries.Count} merged, {result.ThemeDictionaries.Count} themes");
        return result;
    }

    /* <Grid.Visibility><Binding Path="P" Converter="{StaticResource K}"/></Grid.Visibility> (XbfKit's form of a binding with a
     * converter): Uno's reader makes the Binding but leaves its Converter unset, so the converted property keeps the raw value
     * (both lazy sub-layouts of the Calculator's date page show): ConverterBinding makes it, with the converter looked up
     * when the binding is evaluated. */
    static void BindingAttributes(XElement root)
    {
        string[] allowed = ["Path", "Mode", "Converter", "ConverterParameter", "ConverterLanguage", "FallbackValue", "TargetNullValue"];
        foreach (var element in root.Descendants().Where(e => e.Name.LocalName.Contains('.') && e.Parent != null && e.Nodes().Count() == 1 &&
                                                              e.FirstNode is XElement { Name.LocalName: "Binding", HasElements: false }).ToList())
        {
            var dot = element.Name.LocalName.IndexOf('.');
            var member = element.Name.LocalName[(dot + 1)..];
            var parent = element.Parent!;
            var binding = (XElement)element.FirstNode!;
            if (parent.Name.LocalName != element.Name.LocalName[..dot] || member.Contains('.') || parent.Attribute(member) != null) continue;
            if (binding.Attributes().Any(a => a.Name.Namespace != XNamespace.None || !allowed.Contains(a.Name.LocalName))) continue;
            if (binding.Attribute("Converter")?.Value is not { } converter || binding.Attribute("Path")?.Value is not { Length: > 0 } path) continue;
            if (binding.Attributes().Any(a => a.Name.LocalName is "ConverterLanguage" or "FallbackValue" or "TargetNullValue")) continue;
            if (AddConverterBinding(parent, member, path, converter, binding, null)) element.Remove();
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\((\w+):(\w+)\.(\w+)\)$")]
    private static partial System.Text.RegularExpressions.Regex AttachedPath();

    /* the key of a {StaticResource Key}, or null */
    static string? StaticKey(string text)
    {
        text = text.Trim();
        if (!text.StartsWith("{StaticResource ", StringComparison.Ordinal) || !text.EndsWith('}')) return null;
        var key = text["{StaticResource ".Length..^1].Trim();
        return key.Length == 0 || key.Any(c => char.IsWhiteSpace(c) || c is '{' or '}' or '|' or ';') ? null : key;
    }

    static bool AddConverterBinding(XElement parent, string member, string path, string converter, XElement binding, string? relative)
    {
        if ((converter.Length == 0 ? "" : StaticKey(converter)) is not { } key) return false;
        var prm = binding.Attribute("ConverterParameter")?.Value ?? "";
        if (prm.StartsWith('{'))
        {
            if (StaticKey(prm) is not { } resource) return false;
            prm = "@" + resource;
        }
        else if (prm.StartsWith('@')) return false;
        if (prm.Contains(';') || prm.Contains('|') || path.Contains(';') || path.Contains('|')) return false;
        var existing = parent.Attribute(shimNamespace + "ConverterBinding.Bindings")?.Value;
        var spec = $"{member}={path}|{key}|{binding.Attribute("Mode")?.Value}|{prm}" + (relative == null ? "" : "|" + relative);
        parent.SetAttributeValue(shimNamespace + "ConverterBinding.Bindings", existing == null ? spec : existing + ";" + spec);
        if (relative == "TemplatedParent" && parent.Ancestors().FirstOrDefault(a => a.Name.LocalName is "ControlTemplate" or "DataTemplate" or "ItemsPanelTemplate")
                is { Name.LocalName: "ControlTemplate" } template && template.Elements().FirstOrDefault(e => !e.Name.LocalName.Contains('.')) is { } top)
            top.SetAttributeValue(shimNamespace + "TemplateKeyFrames.Root", "True");
        return true;
    }

    /* <Grid.Clip>...<RectangleGeometry.Rect><Binding Path="TemplateSettings.ClipRect"><Binding.RelativeSource><RelativeSource
     * Mode="TemplatedParent"/></Binding.RelativeSource></Binding></RectangleGeometry.Rect> (XbfKit's form of a binding with
     * a relative source): Uno's reader leaves the binding's RelativeSource unset, so it reads the data context and the
     * property keeps its default (Snipping Tool's CommandBar template clips its layout root to an empty rectangle and the
     * "..." button is not drawn). As an attribute, Rect="{Binding TemplateSettings.ClipRect, RelativeSource={RelativeSource
     * TemplatedParent}}", the reader sets it. */
    internal static void RelativeSourceBindings(XElement root)
    {
        foreach (var element in root.Descendants().Where(e => e.Name.LocalName.Contains('.') && e.Parent != null && e.Nodes().Count() == 1 &&
                                                              e.FirstNode is XElement { Name.LocalName: "Binding", HasElements: true }).ToList())
        {
            var dot = element.Name.LocalName.IndexOf('.');
            var member = element.Name.LocalName[(dot + 1)..];
            var parent = element.Parent!;
            var binding = (XElement)element.FirstNode!;
            if (parent.Name.LocalName != element.Name.LocalName[..dot] || member.Contains('.') || parent.Attribute(member) != null) continue;
            if (binding.Elements().Count() != 1 || binding.Elements().Single() is not { Name.LocalName: "Binding.RelativeSource" } holder ||
                holder.Elements().Count() != 1 || holder.Elements().Single() is not { Name.LocalName: "RelativeSource", HasElements: false } relative ||
                relative.Attributes().Any(a => a.Name.Namespace != XNamespace.None || a.Name.LocalName != "Mode") ||
                relative.Attribute("Mode")?.Value is not ("TemplatedParent" or "Self"))
                continue;
            /* an attached property of the application's as the path, (my:Badge.Value): Uno's reader has no names for the binding, whose source then
             * reads the property itself (ConverterBinding, AttachedValue) */
            var own = binding.Attribute("Path")?.Value is { } given && AttachedPath().Match(given) is { Success: true } attached &&
                      binding.GetNamespaceOfPrefix(attached.Groups[1].Value) is { } space && NativeControls.ApplicationType(space, attached.Groups[2].Value) is { } type
                          ? $"@{type}.{attached.Groups[3].Value}" : null;
            if (own != null) binding.SetAttributeValue("Path", own);
            /* with a converter, the way of BindingAttributes, and the relative source with it; for a state trigger always, the application's own
             * included (IsNullOrEmptyStateTrigger), since it is no element and Uno's reader gives it no templated parent; for the application's own
             * controls, whose properties the reader does not know as such (Media Player's DurationSlider.Duration kept its default) */
            if ((binding.Attribute("Converter")?.Value ?? (own != null || parent.Name.LocalName == "StateTrigger" || parent.Parent?.Name.LocalName == "VisualState.StateTriggers" ||
                                                           parent.Name.Namespace != presentation && NativeControls.ApplicationType(parent.Name.Namespace, parent.Name.LocalName) != null ? "" : null)) is { } converter)
            {
                if (binding.Attributes().All(a => a.Name.Namespace == XNamespace.None && a.Name.LocalName is "Path" or "Mode" or "Converter" or "ConverterParameter") &&
                    (binding.Attribute("Path")?.Value ?? "") is var converted &&
                    AddConverterBinding(parent, member, converted, converter, binding, relative.Attribute("Mode")!.Value))
                {
                    element.Remove();
                    if (Ccw.Tracing) Ccw.Log($"relative source binding: {parent.Name.LocalName}.{member} by ConverterBinding, {converted}");
                }
                continue;
            }
            if (binding.Attributes().Any(a => a.Name.Namespace != XNamespace.None || a.Name.LocalName is not ("Path" or "Mode") ||
                                              a.Value.IndexOfAny(['{', '}', ',', '=']) >= 0))
                continue;
            var parts = new List<string>();
            if (binding.Attribute("Path")?.Value is { Length: > 0 } path) parts.Add(path);
            if (binding.Attribute("Mode")?.Value is { Length: > 0 } mode) parts.Add("Mode=" + mode);
            parts.Add("RelativeSource={RelativeSource " + relative.Attribute("Mode")!.Value + "}");
            parent.SetAttributeValue(member, "{Binding " + string.Join(", ", parts) + "}");
            element.Remove();
            if (Ccw.Tracing) Ccw.Log($"relative source binding: {parent.Name.LocalName}.{member} = {parent.Attribute(member)!.Value}");
        }
    }

    /* the content property of an element that holds one object (Content, a Border's Child; of the application's own controls what its metadata
     * says), or null: no such element, or a collection (a panel's Children) */
    static string? SingleContent(XElement e)
    {
        if (e.Name.LocalName.Contains('.')) return null;
        var type = e.Name.Namespace == presentation ? UnoType(e.Name.LocalName)
                 : NativeControls.ApplicationType(e.Name.Namespace, e.Name.LocalName) is { } own ? NativeControls.StandIn(own) : null;
        for (Type? t = type; t != null; t = t.BaseType)
            if (t.GetCustomAttributes(typeof(Mux.Markup.ContentPropertyAttribute), inherit: false).FirstOrDefault() is Mux.Markup.ContentPropertyAttribute { Name: { Length: > 0 } name })
                return t.GetProperty(name)?.PropertyType is { } kind && (kind == typeof(object) || kind == typeof(Mux.UIElement)) ? name : null;
        return null;
    }

    /* A TemplateBinding as the content of a button, a presenter or a border (<ToggleButton><TemplateBinding Property="Header"/></ToggleButton>;
     * the border of Media Player's transport controls that holds all its pages): Uno's reader takes the markup extension in an attribute, so it
     * becomes Content="{TemplateBinding Header}". */
    internal static void ContentTemplateBindings(XElement dict)
    {
        foreach (var binding in dict.Descendants().Where(e => e.Name.LocalName == "TemplateBinding" && e.Parent != null).ToList())
        {
            var parent = binding.Parent!;
            var property = binding.Attribute("Property")?.Value;
            if (property == null || SingleContent(parent) is not { } content || parent.Attribute(content) != null) continue;
            if (parent.Name.LocalName is "Border" or "Viewbox") parent.SetAttributeValue(shimNamespace + "TemplateChild.Path", property);
            else parent.SetAttributeValue(content, "{TemplateBinding " + property + "}");
            binding.Remove();
        }
        /* <SettingsCard.Header><TemplateBinding Property="Header"/></SettingsCard.Header> is Header="{TemplateBinding Header}" */
        foreach (var element in dict.Descendants().Where(e => e.Name.LocalName.Contains('.') && e.Parent != null && e.Nodes().Count() == 1 &&
                                                              e.FirstNode is XElement { Name.LocalName: "TemplateBinding" }).ToList())
        {
            var dot = element.Name.LocalName.IndexOf('.');
            var owner = element.Name.LocalName[..dot];
            var member = element.Name.LocalName[(dot + 1)..];
            var parent = element.Parent!;
            var property = ((XElement)element.FirstNode!).Attribute("Property")?.Value;
            /* an attached one keeps its owner's name (<my:Tips.Content><TemplateBinding .../></my:Tips.Content>) */
            var name = parent.Name.LocalName == owner ? member : element.Name.Namespace == presentation ? (XName)element.Name.LocalName : element.Name;
            if (property == null || parent.Name.LocalName is "Setter" || member.Contains('.') || parent.Attribute(name) != null) continue;
            parent.SetAttributeValue(name, "{TemplateBinding " + property + "}");
            element.Remove();
        }
    }

    /* <Setter Property="Resources"> in a style (the resources of the control: the theme brushes its template reads) has no
     * property to set in Uno; the dictionary becomes one merged into the dictionary that holds the style, where the
     * template's theme resources find it. */
    static void HoistStyleResources(XElement dict)
    {
        foreach (var setter in dict.Descendants().Where(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Resources").ToList())
        {
            var value = setter.Elements().FirstOrDefault(e => e.Name.LocalName == "Setter.Value")?.Elements().FirstOrDefault(e => e.Name.LocalName == "ResourceDictionary");
            if (value == null) continue;
            var root = setter.Ancestors().LastOrDefault(e => e.Name.LocalName == "ResourceDictionary") ?? dict;
            var merged = root.Elements().FirstOrDefault(e => e.Name.LocalName == "ResourceDictionary.MergedDictionaries");
            if (merged == null)
            {
                merged = new XElement(root.Name.Namespace + "ResourceDictionary.MergedDictionaries");
                root.AddFirst(merged);
            }
            var copy = new XElement(value);
            /* the implicit styles of the control's own scope would apply everywhere */
            foreach (var implicitStyle in copy.Elements().Where(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key") == null).ToList())
                implicitStyle.Remove();
            foreach (var ns in value.Ancestors().Reverse().SelectMany(a => a.Attributes()).Where(a => a.IsNamespaceDeclaration))
                if (copy.Attribute(ns.Name) == null) copy.SetAttributeValue(ns.Name, ns.Value);
            merged.Add(copy);
            setter.Remove();
        }
    }

    static string FirstLine(Exception e) => e.GetType().Name + ": " + e.Message.Split('\n')[0];

    // ---- what Uno's XAML reader does not take as Windows writes it ----

    static readonly string[] unoNamespaces =
        ["Microsoft.UI.Xaml", "Microsoft.UI.Xaml.Controls", "Microsoft.UI.Xaml.Controls.Primitives", "Microsoft.UI.Xaml.Media",
         "Microsoft.UI.Xaml.Shapes", "Microsoft.UI.Xaml.Documents", "Microsoft.UI.Xaml.Media.Animation", "Microsoft.UI.Xaml.Input",
         "Microsoft.UI.Xaml.Automation"];

    /* the Uno type a presentation-namespace name stands for, or null */
    internal static Type? UnoType(string name)
    {
        foreach (var ns in unoNamespaces)
            if (NativeTypes.UnoType("Windows.UI.Xaml" + ns["Microsoft.UI.Xaml".Length..] + "." + name) is { } t) return t;
        return null;
    }

    /* A picture's address without a scheme is relative to the file it stands in (UriSource="../Assets/Map.png"), with a leading
     * slash to the package, as on Windows. Uno refuses such a UriSource, with the whole dictionary around it. */
    internal static void RelativePictures(XElement root, string folder)
    {
        foreach (var e in root.DescendantsAndSelf())
            foreach (var a in e.Attributes())
            {
                if (a.Name.LocalName is not ("UriSource" or "ImageSource") && !(a.Name.LocalName == "Source" && e.Name.LocalName == "Image")) continue;
                var value = a.Value.Trim().Replace('\\', '/');
                if (value.Length == 0 || value[0] == '{' || value.Contains(':')) continue;
                if (Uri.TryCreate(new Uri("ms-appx:///" + folder), value, out var absolute)) a.Value = absolute.AbsoluteUri;
            }
    }

    /* ms-appx:/// is the application's package, but Uno resolves it in its own folder (the shim's assets and Uno's
     * fonts are there). A package file named this way, in an attribute or a text value (FontFamily
     * "ms-appx:///Assets/CalculatorIcons.ttf#Calculator Fluent Icons", Image Source), becomes a file: URI of the file in
     * the package; what is not in the package stays as it is. */
    internal static void MapPackageUris(XElement root)
    {
        foreach (var a in root.DescendantsAndSelf().SelectMany(e => e.Attributes()))
            if ((PackageUri.Map(a.Value) ?? PackageUri.MapList(a.Value)) is { } mapped) a.Value = mapped;
        /* a font family list keeps its first family; the later font files become the application's fallback fonts */
        foreach (var e in root.DescendantsAndSelf())
        {
            if (e.Attribute("FontFamily") is { } family && family.Value.Contains(',') && !family.Value.TrimStart().StartsWith('{'))
                family.Value = FamilyListFonts.FirstFamily(family.Value);
            if (e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value is "FontFamily" or "TextElement.FontFamily" &&
                e.Attribute("Value") is { } value && value.Value.Contains(',') && !value.Value.TrimStart().StartsWith('{'))
                value.Value = FamilyListFonts.FirstFamily(value.Value);
        }
        foreach (var t in root.DescendantNodes().OfType<XText>())
            if (PackageUri.Map(t.Value.Trim()) is { } mapped) t.Value = mapped;
    }

    /* A CommandBar template's "..." icon is a 20 px glyph in a box AppBarExpandButtonCircleDiameter (3 px) high: WinUI
     * arranges the glyph's text at its full line height centred on the box and clips it there, which leaves the dots.
     * Uno arranges the text at the centred offset but with the box's height and cuts the dots to two of their three pixel
     * rows (Snipping Tool's toolbar). Without the Height the icon takes the line's height, centred at the same place: the
     * whole dots land where WinUI draws them. */
    internal static void UnclampEllipsisIcons(XElement root)
    {
        foreach (var e in root.DescendantsAndSelf())
            if (e.Name.LocalName == "FontIcon" && e.Attribute("Height") is { } height &&
                height.Value.Replace(" ", "", StringComparison.Ordinal) == "{ThemeResourceAppBarExpandButtonCircleDiameter}")
                height.Remove();
    }

    /* conditional XAML namespaces (xmlns:c="...presentation?IsApiContractPresent(Windows.Foundation.UniversalApiContract,7)"):
     * what they hold is kept on the plain namespace when the condition holds, removed when it does not. Every
     * UniversalApiContract version of Windows 11 (up to 19) is present; other contracts and queries are taken as
     * absent. */
    internal static void ResolveConditionalNamespaces(XElement root)
    {
        static bool? Holds(string ns)
        {
            var q = ns.IndexOf('?');
            if (q < 0) return null;
            var query = ns[(q + 1)..].Replace(" ", "");
            bool present = query.StartsWith("IsApiContractPresent(", StringComparison.Ordinal);
            if (!present && !query.StartsWith("IsApiContractNotPresent(", StringComparison.Ordinal))
            {
                /* what is taken as absent is "not present": IsTypeNotPresent, IsPropertyNotPresent (the fallback of
                 * an IsTypePresent pair stays) */
                var name = query.IndexOf('(') is var p and > 0 ? query[..p] : query;
                return name.EndsWith("NotPresent", StringComparison.Ordinal);
            }
            var args = query[(query.IndexOf('(') + 1)..].TrimEnd(')').Split(',');
            bool holds = args.Length >= 2 && args[0] == "Windows.Foundation.UniversalApiContract" &&
                         int.TryParse(args[1], System.Globalization.CultureInfo.InvariantCulture, out var v) && v <= 19;
            return present ? holds : !holds;
        }
        static XNamespace Plain(XNamespace ns) => ns.NamespaceName[..ns.NamespaceName.IndexOf('?')];

        foreach (var e in root.DescendantsAndSelf().Reverse().ToList())
        {
            if (Holds(e.Name.NamespaceName) is { } keep)
            {
                if (!keep) { e.Remove(); continue; }
                e.Name = Plain(e.Name.Namespace) + e.Name.LocalName;
            }
            foreach (var a in e.Attributes().ToList())
            {
                if (a.IsNamespaceDeclaration)
                {
                    if (a.Value.Contains('?')) a.Remove();
                    continue;
                }
                if (Holds(a.Name.NamespaceName) is not { } keepAttribute) continue;
                a.Remove();
                if (keepAttribute) e.SetAttributeValue(a.Name.LocalName, a.Value);
            }
        }
    }

    /* TargetType="CalculatorButton": the compiled XAML names an application type without its prefix; the prefix of
     * the application namespace that has it */
    internal static void QualifyTargetTypes(XElement root)
    {
        /* an ItemsStackPanel in the panel of a plain ItemsControl (the Calculator's expression tokens): it is made for ListView and
         * stays zero wide in Uno's ItemsControl; the StackPanel is what it stands for there */
        foreach (var panel in root.DescendantsAndSelf().Where(e => e.Name.LocalName == "ItemsStackPanel").ToList())
        {
            if (panel.Parent?.Name.LocalName != "ItemsPanelTemplate" || panel.Parent.Parent?.Name.LocalName != "ItemsControl.ItemsPanel" ||
                panel.Parent.Parent.Parent?.Name.LocalName != "ItemsControl") continue;
            panel.Name = panel.Name.Namespace + "StackPanel";
            foreach (var a in panel.Attributes().Where(a => a.Name.LocalName is "ItemsUpdatingScrollMode" or "CacheLength" or "AreStickyGroupHeadersEnabled" or
                                                           "GroupHeaderPlacement" or "GroupPadding").ToList())
                a.Remove();
        }
        /* an application type of that name wins over Uno's (the Calculator's TitleBar, Uno's Controls.TitleBar) */
        foreach (var e in root.DescendantsAndSelf())
        {
            var a = e.Attribute("TargetType");
            if (a == null || a.Value.Contains(':')) continue;
            foreach (var ns in e.Attributes().Concat(e.Ancestors().SelectMany(p => p.Attributes())).Where(d => d.IsNamespaceDeclaration))
            {
                if (!ns.Value.StartsWith("using:", StringComparison.Ordinal)) continue;
                if (NativeControls.StandIn(ns.Value["using:".Length..] + "." + a.Value) == null) continue;
                a.Value = ns.Name.LocalName + ":" + a.Value;
                break;
            }
        }
    }

    /* the decompiled XAML writes an attached property in a style setter without its owner (Property="AccessibilityView"
     * for AutomationProperties.AccessibilityView): when the style's target type has no property of that name, the Uno
     * class with an attached property of that name (static SetX and XProperty) owns it */
    static readonly string[] preferredOwners = ["ScrollViewer", "AutomationProperties", "ToolTipService", "Grid", "Canvas", "Typography"];
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> attachedOwners = new();

    static string? AttachedOwner(string property) => attachedOwners.GetOrAdd(property, p =>
    {
        bool Owns(Type t) =>
            t.GetMethod("Set" + p, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) is { } set &&
            set.GetParameters().Length == 2 &&
            (t.GetProperty(p + "Property", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) != null ||
             t.GetField(p + "Property", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) != null);
        foreach (var name in preferredOwners)
            if (UnoType(name) is { } t && Owns(t)) return name;
        foreach (var t in typeof(Mux.UIElement).Assembly.GetExportedTypes())
            if (unoNamespaces.Contains(t.Namespace) && Owns(t)) return t.Name;
        return null;
    });

    static bool HasProperty(Type t, string p) =>
        t.GetProperty(p, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.FlattenHierarchy) != null ||
        t.GetProperty(p + "Property", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.FlattenHierarchy) != null ||
        t.GetField(p + "Property", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.FlattenHierarchy) != null;

    /* XbfKit writes the time spans of animations (KeyTime="0.367", Duration, BeginTime) as seconds; Uno reads a
     * TimeSpan text */
    static readonly string[] timeAttributes = ["KeyTime", "Duration", "BeginTime"];

    internal static void FixTimeSpans(XElement root)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var e in root.DescendantsAndSelf())
            foreach (var name in timeAttributes)
                if (e.Attribute(name) is { } a && double.TryParse(a.Value, System.Globalization.NumberStyles.Float, c, out var seconds))
                    a.Value = TimeSpan.FromSeconds(seconds).ToString("c", c);
    }

    /* <Grid.Lights> (XamlLight, the light that follows the pointer): Uno draws no lights and has no list to put them in, and
     * its reader would refuse the whole page */
    static void RemoveLights(XElement root)
    {
        foreach (var e in root.Descendants().Where(e => e.Name.LocalName.EndsWith(".Lights", StringComparison.Ordinal) && !e.Name.NamespaceName.StartsWith("using:", StringComparison.Ordinal)).ToList())
        {
            Ccw.Log($"{e.Name.LocalName} ({e.Elements().Count()} lights): not drawn, left out");
            e.Remove();
        }
    }

    internal static void QualifyAttachedSetters(XElement root)
    {
        FixTimeSpans(root);
        RemoveLights(root);
        foreach (var setter in root.Descendants().Where(e => e.Name.LocalName == "Setter").ToList())
        {
            var a = setter.Attribute("Property");
            if (a == null || a.Value.Contains('.') || a.Value.Contains('(')) continue;
            var target = setter.Ancestors().FirstOrDefault(p => p.Name.LocalName == "Style")?.Attribute("TargetType")?.Value;
            if (target == null) continue;
            Type? type = null;
            bool has;
            var colon = target.IndexOf(':');
            if (colon < 0)
            {
                if ((type = UnoType(target)) == null) continue;
                has = HasProperty(type, a.Value);
            }
            else if (setter.GetNamespaceOfPrefix(target[..colon]) is { } ns && ns.NamespaceName.StartsWith("using:", StringComparison.Ordinal))
            {
                /* an application type: its Uno base's properties, and those the application registers (not the
                 * stand-in's own forwarding members, made for every setter name) */
                var full = ns.NamespaceName["using:".Length..] + "." + target[(colon + 1)..];
                if (ns == standInNamespace && typeof(Microsoft.UI.Xaml.Controls.InkCanvas).Assembly.GetType(full) is { } own)
                    has = HasProperty(own, a.Value); /* XamlShim's own control (InkToolbarPenButton) */
                /* a class of WinUI 2 is Uno's class of that name, not the application's (muxc:NavigationView.PaneDisplayMode) */
                else if (full.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) && typeof(Mux.UIElement).Assembly.GetType(full) is { } winui)
                    has = HasProperty(winui, a.Value);
                else if ((type = NativeControls.StandIn(full)) == null) continue;
                else has = HasProperty(type.BaseType!, a.Value) || NativeControls.FindProperty(full, a.Value) != null;
            }
            else continue;
            if (has) continue;
            if (AttachedOwner(a.Value) is { } owner) a.Value = owner + "." + a.Value;
            else
            {
                /* a property Uno does not have (RichEditBox.ContentLinkForegroundColor): the setter is left out */
                Ccw.Log($"setter {target}.{a.Value}: no such property in Uno, left out");
                setter.Remove();
            }
        }
    }

    /* entries Uno's reader rejects in a resource dictionary, taken out and added after it is loaded:
     * <StaticResource x:Key ResourceKey/> (another resource under a second key) and enumeration values written as
     * element text (<ApplicationTheme x:Key>Dark</ApplicationTheme>) */
    /* Value gets the dictionary the entry goes into and the root */
    internal sealed record Deferred(string? Theme, string Key, Func<Mux.ResourceDictionary, Mux.ResourceDictionary, object?> Value);

    internal static List<Deferred> TakeDeferred(XElement dict)
    {
        var deferred = new List<Deferred>();
        /* theme: the key of the theme dictionary; of: the theme whose values it has */
        void Scan(XElement d, string? theme, string? of)
        {
            foreach (var e in d.Elements().ToList())
            {
                var key = e.Attribute(X + "Key")?.Value;
                var local = e.Name.LocalName;
                if (local == "ResourceDictionary.ThemeDictionaries")
                    foreach (var t in e.Elements()) Scan(t, t.Attribute(X + "Key")?.Value, ThemeOf(t));
                else if (local == "ResourceDictionary.MergedDictionaries")
                    foreach (var m in e.Elements()) Scan(m, theme, of);
                else if (local == "StaticResource" && key != null && e.Attribute("ResourceKey") is { } target)
                {
                    e.Remove();
                    /* an alias inside a theme dictionary names the resource of the same theme: Find alone reads it in the
                     * application's theme, and the dark (Default) and light dictionaries would both get the light value */
                    deferred.Add(new(theme, key, (into, root) => InTheme(of, () =>
                        (theme != of && into.TryGetValue(target.Value, out var beside, shouldCheckSystem: false) ? beside : null) ??
                        (of != null ? FindInTheme(into, target.Value, of) ?? FindInTheme(root, target.Value, of) ??
                                      FindInTheme(Mux.Application.Current.Resources, target.Value, of) : null)
                        ?? Find(into, target.Value) ?? Find(root, target.Value))));
                }
                else if (key != null && ValueText(e) is { } text)
                {
                    e.Remove();
                    deferred.Add(new(theme, key, (_, _) => ValueResource.Parse(local, text)));
                }
            }
        }
        Scan(dict, null, null);
        return deferred;
    }

    /* the theme whose values a theme dictionary has, by its key and those beside it. "Default" is what a theme gets that has none of its own: the dark one beside a
     * "Light" (and called "Default" here), the light one beside a "Dark"; alone it serves both, and null means the active theme */
    static string? ThemeOf(XElement dictionary)
    {
        var key = dictionary.Attribute(X + "Key")?.Value;
        if (key != "Default") return key;
        bool Beside(string name) => dictionary.Parent!.Elements().Any(e => e.Attribute(X + "Key")?.Value == name);
        return Beside("Light") ? "Default" : Beside("Dark") ? "Light" : null;
    }

    /* <StaticResource x:Key ResourceKey/> in the resources of an element inside the content (Uno's reader has no type
     * StaticResource): a ResourceAlias markup extension, whose value is the resource it names */
    internal static readonly XNamespace shimNamespace = "using:" + typeof(ResourceAlias).Namespace;

    /* the resource an alias names, if an element around it has it in its own resources (those of the same theme first, by ThemeOf():
     * the alias's own theme dictionary, then the one its theme gets there): the application's resources do not have it, so ResourceAlias
     * would not find it */
    static XElement? AliasTarget(XElement alias)
    {
        var key = alias.Attribute("ResourceKey")!.Value;
        var own = alias.Ancestors().FirstOrDefault(a => a.Parent?.Name.LocalName == "ResourceDictionary.ThemeDictionaries");
        string?[] themes = own == null ? [] : ThemeOf(own) switch
        {
            "Default" or "Dark" => ["Dark", "Default"],
            "Light" => ["Light", "Default"],
            var other => [other ?? own.Attribute(X + "Key")?.Value]
        };
        bool Names(XElement e) => e != alias && e.Attribute(X + "Key")?.Value == key;
        foreach (var resources in alias.Ancestors().SelectMany(a => a.Elements()).Where(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)))
        {
            var dictionary = resources.Elements().FirstOrDefault(e => e.Name.LocalName == "ResourceDictionary") ?? resources;
            var there = dictionary.Elements().Where(e => e.Name.LocalName == "ResourceDictionary.ThemeDictionaries").Elements().ToList();
            var themed = own != null && there.Contains(own) ? own
                : themes.Select(name => there.FirstOrDefault(t => name != null && t.Attribute(X + "Key")?.Value == name)).FirstOrDefault(t => t != null);
            if ((themed?.Elements().FirstOrDefault(Names) ?? dictionary.Elements().FirstOrDefault(Names)) is { } found) return found;
        }
        return null;
    }

    /* the text of an element that is a value of the framework (<Visibility x:Key="K">Collapsed</Visibility>, <Duration>, <Thickness>):
     * Uno's reader knows only the primitive ones of the x: namespace this way */
    static string? ValueText(XElement e) =>
        e.Name.Namespace == presentation && !e.HasElements && e.Value.Trim() is { Length: > 0 } text && UnoType(e.Name.LocalName) is { IsValueType: true } ? text : null;

    /* a markup extension that is the only content of <Grid.Resources> is taken by Uno's reader as the value of the property
     * (Resources set to the resource, or to null): the entries go into an explicit dictionary */
    static void InDictionary(XElement e)
    {
        if (e.Parent is not { } property || !property.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal) ||
            property.Elements().Any(c => c.Name.LocalName == "ResourceDictionary")) return;
        var entries = property.Elements().ToList();
        foreach (var entry in entries) entry.Remove();
        property.Add(new XElement(presentation + "ResourceDictionary", entries));
    }

    internal static void AliasResources(XElement root)
    {
        foreach (var e in root.Descendants().Where(e => e.Attribute(X + "Key") != null && ValueText(e) != null).ToList())
        {
            var text = ValueText(e)!;
            e.SetAttributeValue("Type", e.Name.LocalName);
            e.SetAttributeValue("Text", text);
            e.Name = shimNamespace + nameof(ValueResource);
            e.RemoveNodes();
            InDictionary(e);
        }
        foreach (var e in root.Descendants().Where(e => e.Name.LocalName == "StaticResource" && e.Attribute("ResourceKey") != null).ToList())
        {
            var target = AliasTarget(e);
            for (int i = 0; i < 8 && target?.Name.LocalName == "StaticResource" && target.Attribute("ResourceKey") != null; i++) target = AliasTarget(target);
            if (target != null && target.Name.LocalName is not ("StaticResource" or nameof(ResourceAlias)))
            {
                var copy = new XElement(target);
                copy.SetAttributeValue(X + "Key", e.Attribute(X + "Key")?.Value);
                e.ReplaceWith(copy);
                continue;
            }
            if (e.Ancestors().FirstOrDefault(a => a.Parent?.Name.LocalName == "ResourceDictionary.ThemeDictionaries") is { } themed && ThemeOf(themed) is { } theme)
                e.SetAttributeValue("Theme", theme);
            e.Name = shimNamespace + nameof(ResourceAlias);
            InDictionary(e);
        }
    }

    /* runs the lookup with Uno's ambient requested theme set to the theme dictionary's ("Default" and "Dark" are dark): its resource lookups
     * read the active theme from there, not from an argument */
    internal static object? InTheme(string? theme, Func<object?> lookup)
    {
        var scope = theme switch { "Default" or "Dark" => "Dark", "Light" => "Light", _ => null };
        IDisposable? opened = null;
        if (scope != null)
            try
            {
                const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                                                           System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
                var core = typeof(Mux.UIElement).Assembly.GetType("Uno.UI.Xaml.Core.CoreServices");
                var instance = core?.GetProperty("Instance", any)?.GetValue(null);
                var method = core?.GetMethod("ScopeRequestedThemeForSubTree", any);
                if (instance != null && method != null)
                    opened = method.Invoke(instance, [Enum.Parse(method.GetParameters()[0].ParameterType, scope)]) as IDisposable;
                else Ccw.Log($"theme scope: CoreServices {(core == null ? "not found" : "has no ScopeRequestedThemeForSubTree")}");
            }
            catch (Exception e) { Ccw.Log($"theme scope: {FirstLine(e)}"); }
        try { return lookup(); }
        finally { opened?.Dispose(); }
    }

    /* the application's resource of that key in the theme dictionary named theme ("Default" is the dark one) */
    internal static object? ThemeResource(string key, string theme) =>
        Mux.Application.Current?.Resources is { } resources ? FindInTheme(resources, key, theme) : null;

    /* the resource of a theme ("Light"; "Default" and "Dark" both mean the dark one), in the dictionary, its merged dictionaries and their
     * theme dictionaries. One dictionary calls the dark theme "Dark" (Media Player), another "Default" (WinUI's). "Dark" is asked first: a
     * "Default" beside it has the light values. A light value in such a "Default" is not found here; Find() has it by the scope */
    static object? FindInTheme(Mux.ResourceDictionary d, string key, string theme, int depth = 0)
    {
        if (depth > 8) return null;
        var dark = theme is "Dark" or "Default";
        if ((d.ThemeDictionaries.TryGetValue(dark ? "Dark" : theme, out var t) || (dark && d.ThemeDictionaries.TryGetValue("Default", out t))) && t is Mux.ResourceDictionary td)
        {
            if (td.TryGetValue(key, out var v)) return v;
            if (FindInTheme(td, key, theme, depth + 1) is { } nested) return nested;
        }
        foreach (var m in d.MergedDictionaries)
            if (FindInTheme(m, key, theme, depth + 1) is { } found) return found;
        return null;
    }

    static object? Find(Mux.ResourceDictionary root, string key) =>
        root.TryGetValue(key, out var v) ? v : Mux.Application.Current.Resources.TryGetValue(key, out v) ? v : null;

    /* Style.BasedOn="{StaticResource Key}": Uno's reader leaves it null when the key is not resolved while it reads
     * (Style.BasedOn is not a dependency property, so nothing resolves it later), which drops every inherited setter
     * (the Calculator's NumericButtonStyle* keep only their FontSize). Set from the XAML once the dictionary is built:
     * the base is looked up in the style's dictionary, the root dictionary, the application's and then the framework's. */
    static void FixBasedOn(XElement dictXml, Mux.ResourceDictionary dict, Mux.ResourceDictionary root, string what)
    {
        int byReader = 0, filled = 0, corrected = 0, resourceRefs = 0;
        var missing = new List<string>();
        void Fix(XElement xml, Mux.ResourceDictionary d)
        {
            var merged = 0;
            foreach (var e in xml.Elements())
            {
                var local = e.Name.LocalName;
                if (local == "ResourceDictionary.ThemeDictionaries")
                {
                    foreach (var t in e.Elements())
                        if (t.Attribute(X + "Key")?.Value is { } k && d.ThemeDictionaries.TryGetValue(k, out var td) && td is Mux.ResourceDictionary theme)
                            Fix(t, theme);
                }
                else if (local == "ResourceDictionary.MergedDictionaries")
                {
                    foreach (var m in e.Elements())
                    {
                        if (merged < d.MergedDictionaries.Count && m.Attribute("Source") == null) Fix(m, d.MergedDictionaries[merged]);
                        merged++;
                    }
                }
                else if (local == "Style" && e.Attribute("BasedOn")?.Value is { } basedOn)
                {
                    var style = StyleOf(e, d);
                    if (style == null) continue;
                    var key = MarkupKey(basedOn);
                    if (key == null) { if (style.BasedOn != null) byReader++; continue; }
                    var found = (d.TryGetValue(key, out var v) ? v : null) ?? (root.TryGetValue(key, out v) ? v : null) ??
                                (Mux.Application.Current?.Resources is { } app && app.TryGetValue(key, out v) ? v : null) ??
                                Uno.UI.ResourceResolver.ResolveResourceStatic<Mux.Style>(key);
                    /* the reader's BasedOn is kept only when it is the named style: for a key it cannot resolve yet it
                     * takes the target type's default style instead (the Calculator's SquareIconButtonStyle came out based
                     * on DefaultButtonStyle, not on SubtleButtonStyle, so its icons lost their font, size and padding) */
                    if (style.BasedOn != null && (found == null || ReferenceEquals(style.BasedOn, found))) { byReader++; continue; }
                    if (found is Mux.Style b && !ReferenceEquals(b, style) && !style.IsSealed)
                    {
                        if (style.BasedOn != null) corrected++;
                        else filled++;
                        style.BasedOn = b;
                    }
                    else missing.Add(key);
                }
                else if (e.Attribute(X + "Key")?.Value is { } objectKey && d.TryGetValue(objectKey, out var resource) && resource != null)
                {
                    /* an object of the resources with {StaticResource Key} attributes (the application's template selectors):
                     * the reader leaves them null as it does BasedOn, so they are set from the dictionaries once it is built */
                    foreach (var a in e.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None))
                    {
                        var refKey = MarkupKey(a.Value);
                        var property = refKey == null ? null : resource.GetType().GetProperty(a.Name.LocalName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                        if (refKey == null || property == null || !property.CanWrite || !property.CanRead || property.GetValue(resource) != null) continue;
                        var target = (d.TryGetValue(refKey, out var v) ? v : null) ?? (root.TryGetValue(refKey, out v) ? v : null) ??
                                     (Mux.Application.Current?.Resources is { } app && app.TryGetValue(refKey, out v) ? v : null);
                        if (target != null && property.PropertyType.IsInstanceOfType(target)) { property.SetValue(resource, target); resourceRefs++; }
                        else missing.Add(refKey);
                    }
                }
            }
        }
        try { Fix(dictXml, dict); }
        catch (Exception ex) { Ccw.Log($"{what} resources: BasedOn not completed: {FirstLine(ex)}"); }
        if (byReader + filled + corrected + resourceRefs + missing.Count > 0)
            Ccw.Log($"{what} resources: BasedOn set by the reader {byReader}, filled {filled}, corrected {corrected}, object references filled {resourceRefs}" +
                    (missing.Count > 0 ? $", not found {string.Join(" ", missing.Distinct())}" : ""));
    }

    /* the style an element of a dictionary's XAML became: by its x:Key, else (implicit style) by its target type */
    static Mux.Style? StyleOf(XElement e, Mux.ResourceDictionary d)
    {
        if (e.Attribute(X + "Key")?.Value is { } key) return d.TryGetValue(key, out var v) ? v as Mux.Style : null;
        var target = e.Attribute("TargetType")?.Value;
        if (target == null) return null;
        var name = target[(target.LastIndexOfAny([':', '.']) + 1)..];
        foreach (var kv in d)
            if (kv.Key is Type t && t.Name == name && kv.Value is Mux.Style s) return s;
        return null;
    }

    /* Key of "{StaticResource Key}", "{StaticResource ResourceKey=Key}" or "{ThemeResource Key}" */
    static string? MarkupKey(string markup)
    {
        var m = ResourceMarkup().Match(markup);
        return m.Success ? m.Groups[1].Value : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\{\s*(?:StaticResource|ThemeResource)\s+(?:ResourceKey\s*=\s*)?([^}\s]+)\s*\}$")]
    private static partial System.Text.RegularExpressions.Regex ResourceMarkup();

    internal static void ApplyDeferred(Mux.ResourceDictionary root, List<Deferred> deferred)
    {
        foreach (var d in deferred)
        {
            var into = root;
            if (d.Theme != null)
            {
                if (!root.ThemeDictionaries.TryGetValue(d.Theme, out var t) || t is not Mux.ResourceDictionary theme)
                    root.ThemeDictionaries[d.Theme] = theme = new Mux.ResourceDictionary();
                into = theme;
            }
            var value = d.Value(into, root);
            if (value == null) { Ccw.Log($"application resource {d.Key}: not found as resource"); continue; }
            into[d.Key] = value;
        }
    }

    /* the bytes of the resource Files/<relative> in <root>\resources.pri, or null */
    static byte[]? FromPri(string root, string relative)
    {
        var pri = Path.Combine(root, "resources.pri");
        if (!File.Exists(pri)) return null;
        var want = "\\Files\\" + relative.Replace('/', '\\');
        using var stream = File.OpenRead(pri);
        var file = PriFormat.PriFile.Parse(stream);
        foreach (var map in file.Sections.OfType<PriFormat.ResourceMapSection>())
        {
            foreach (var set in map.CandidateSets.Values)
            {
                var item = file.GetResourceMapItemByRef(set.ResourceMapItem);
                if (!item.FullName.EndsWith(want, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var candidate in set.Candidates)
                {
                    var span = candidate.Data ?? (candidate.DataItem is { } r ? file.GetDataItemByRef(r) : null);
                    if (span is not { } s) continue;
                    var bytes = new byte[s.Length];
                    stream.Position = s.Offset;
                    stream.ReadExactly(bytes);
                    switch (candidate.Type)
                    {
                    case PriFormat.ResourceValueType.EmbeddedData:
                        Ccw.Log($"XBF {item.FullName}: {bytes.Length} bytes embedded in resources.pri");
                        return bytes;
                    case PriFormat.ResourceValueType.Path:
                    case PriFormat.ResourceValueType.AsciiPath:
                    case PriFormat.ResourceValueType.Utf8Path:
                        var text = candidate.Type == PriFormat.ResourceValueType.Path
                            ? System.Text.Encoding.Unicode.GetString(bytes) : System.Text.Encoding.UTF8.GetString(bytes);
                        var path = Path.Combine(root, text.TrimEnd('\0'));
                        Ccw.Log($"XBF {item.FullName}: file {path}");
                        return File.Exists(path) ? File.ReadAllBytes(path) : null;
                    }
                }
            }
        }
        return null;
    }

    static string UriText(IntPtr uri)
    {
        if (Ccw.QueryInterface(uri, Iids.Foundation_IUriRuntimeClass, out var p) < 0) return "";
        IntPtr h;
        Foundation_IUriRuntimeClass_Call.get_AbsoluteUri(p, &h);
        Ccw.ComRelease(p);
        var s = HString.Read(h);
        HString.Delete(h);
        return s;
    }
}
