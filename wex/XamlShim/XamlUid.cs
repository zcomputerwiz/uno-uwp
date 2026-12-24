// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// x:Uid: the texts of an element are the resources Resources/<uid>/<property> of the package (Greeting.Text in a .resw file, or
// Greeting.[using:Windows.UI.Xaml.Automation]AutomationProperties.Name for an attached property). The XAML framework sets them when it
// builds the element, and they win over what the page has. Uno does this in generated code only, not when it reads XAML at run time, so
// headings, buttons and menu items of an application had no text (Media Player has 187 such elements, the Calculator none).
// XbfLoader calls this on every page it decompiles, before anything else looks at the properties.
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace XamlShim.Abi;

public static unsafe class XamlUid
{
    static readonly XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    static readonly XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    /* a resource below a uid: the names from the property on, the map and the key for the system's lookup, and the text when there is no choice */
    internal sealed record Entry(string[] Property, string Map, string Key, string? Text);

    static readonly Lazy<Dictionary<string, List<Entry>>> package = new(() =>
    {
        var entries = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        try { ReadPackage(entries); }
        catch (Exception e) { Ccw.Log($"x:Uid: resources.pri: {e.GetType().Name}: {e.Message}"); }
        return entries;
    });

    internal static void Apply(XElement root) => Apply(root, null);

    internal static void Apply(XElement root, Dictionary<string, List<Entry>>? entries)
    {
        foreach (var e in root.DescendantsAndSelf().Where(e => e.Attribute(xaml + "Uid") != null).ToList())
        {
            var uid = e.Attribute(xaml + "Uid")!.Value;
            /* /File/Uid names another resource file or a library's */
            var path = uid.StartsWith('/') ? uid[1..].Replace('/', '\\') : "Resources\\" + uid;
            if (!(entries ?? package.Value).TryGetValue(path, out var found)) continue;
            foreach (var entry in found)
                if ((entry.Text ?? SystemText(entry)) is { } text) Set(e, entry.Property, text);
        }
    }

    static void Set(XElement e, string[] property, string text)
    {
        XName name;
        const string brackets = "[using:";
        if (property.Length == 1) name = property[0];
        else if (property.Length == 2 && property[0].StartsWith(brackets, StringComparison.Ordinal) && property[0].IndexOf(']') is var end && end > 0)
        {
            var space = property[0][brackets.Length..end];
            var member = property[0][(end + 1)..] + "." + property[1];
            /* the framework's namespaces are XAML's default one */
            name = space == "Windows.UI.Xaml" || space.StartsWith("Windows.UI.Xaml.", StringComparison.Ordinal) ? member : XNamespace.Get("using:" + space) + member;
        }
        else { Ccw.Log($"x:Uid: {string.Join('/', property)}: not a property"); return; }
        /* the same property written as an element, or as the element's content */
        if (property.Length == 1)
        {
            e.Elements().Where(c => c.Name.LocalName == e.Name.LocalName + "." + property[0]).Remove();
            if (property[0] is "Content" or "Text")
            {
                if (e.Elements().Any(c => !c.Name.LocalName.Contains('.'))) return;
                e.Nodes().OfType<XText>().ToList().ForEach(t => t.Remove());
            }
        }
        if (name.Namespace == presentation) name = name.LocalName;
        /* a text that begins with a brace is no markup extension */
        e.SetAttributeValue(name, text.StartsWith('{') ? "{}" + text : text);
    }

    static void ReadPackage(Dictionary<string, List<Entry>> entries)
    {
        var pri = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? ".", "resources.pri");
        if (!File.Exists(pri)) return;
        var bytes = File.ReadAllBytes(pri);
        using var stream = new MemoryStream(bytes, writable: false);
        var file = PriFormat.PriFile.Parse(stream);
        foreach (var map in file.Sections.OfType<PriFormat.ResourceMapSection>())
            foreach (var set in map.CandidateSets.Values)
            {
                if (set.Candidates.Count == 0 || set.Candidates[0] is not { } first ||
                    first.Type is not (PriFormat.ResourceValueType.String or PriFormat.ResourceValueType.AsciiString or PriFormat.ResourceValueType.Utf8String)) continue;
                var parts = file.GetResourceMapItemByRef(set.ResourceMapItem).FullName.Split('\\', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;
                string? text = null;
                if (set.Candidates.Count == 1 && first.SourceFile == null && (first.Data ?? (first.DataItem is { } r ? file.GetDataItemByRef(r) : null)) is { } span)
                    text = (first.Type switch
                    {
                        PriFormat.ResourceValueType.String => Encoding.Unicode,
                        PriFormat.ResourceValueType.AsciiString => Encoding.ASCII,
                        _ => Encoding.UTF8,
                    }).GetString(bytes, (int)span.Offset, (int)span.Length).TrimEnd('\0');
                Add(entries, parts, text);
            }
    }

    /* File\Uid\Property: under every name that can be the uid's */
    internal static void Add(Dictionary<string, List<Entry>> entries, string[] parts, string? text)
    {
        for (int n = Math.Max(2, parts.Length - 2); n < parts.Length; n++)
        {
            /* the class of an attached property is no uid */
            if (parts[n - 1].StartsWith('[')) continue;
            /* two names left are an attached property's */
            if (parts.Length - n == 2 && !parts[n].StartsWith('[')) continue;
            var uid = string.Join('\\', parts[..n]);
            if (!entries.TryGetValue(uid, out var list)) entries[uid] = list = [];
            list.Add(new Entry(parts[n..], parts[0], string.Join('/', parts[1..]), text));
        }
    }

    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, Guid* iid, IntPtr* factory);

    static readonly Dictionary<string, IntPtr> loaders = new(StringComparer.OrdinalIgnoreCase);

    /* the candidate the system chooses (the user's language): ResourceLoader.GetForViewIndependentUse(map).GetString(key) */
    static string? SystemText(Entry entry)
    {
        IntPtr loader;
        lock (loaders)
            if (!loaders.TryGetValue(entry.Map, out loader))
            {
                IntPtr name = HString.Create("Windows.ApplicationModel.Resources.ResourceLoader"), map = HString.Create(entry.Map), factory = IntPtr.Zero;
                var statics2 = new Guid("0cc04141-6466-4989-9494-0b82dfc53f1f");   /* IResourceLoaderStatics2; GetForViewIndependentUseWithName is its fourth method */
                int made = RoGetActivationFactory(name, &statics2, &factory);
                if (made >= 0) made = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)factory)[9])(factory, map, &loader);
                if (made < 0) { Ccw.Log($"x:Uid: resource loader for {entry.Map}: {made:x8}"); loader = IntPtr.Zero; }
                if (factory != IntPtr.Zero) Ccw.ComRelease(factory);
                HString.Delete(map);
                HString.Delete(name);
                loaders[entry.Map] = loader;
            }
        if (loader == IntPtr.Zero) return null;
        IntPtr key = HString.Create(entry.Key), value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)loader)[6])(loader, key, &value);
        HString.Delete(key);
        if (hr < 0) { Ccw.Log($"x:Uid: {entry.Map}/{entry.Key}: {hr:x8}"); return null; }
        var text = HString.Read(value);
        HString.Delete(value);
        return text;
    }
}
