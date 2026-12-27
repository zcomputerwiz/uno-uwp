// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Compiled XAML names a member with the type that declares it. For a member that an application's class inherits from another class of the
// application the decompiled file then has the base class's name: <a:OpacityAnimation Animation.Duration="..."/>, and for a generic base an
// encoded one (Animation_x0060_2_x003C_..._x003E_.From). Read like that it is an attached property of an unknown class, and was left out: the
// toolkit's animations had no duration, no values and no target. Such a member is written with its name alone, before anything else reads it.
using System.Xml;
using System.Xml.Linq;

namespace XamlShim.Abi;

static class InheritedMembers
{
    /* bases: the application's own base classes of one of its types, by full name */
    internal static void Rewrite(XElement root, Func<string, string[]> bases)
    {
        foreach (var element in root.DescendantsAndSelf().Where(e => !e.Name.LocalName.Contains('.')).ToList())
        {
            var attributes = element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName.Contains('.')).ToList();
            var properties = element.Elements().Where(e => Split(e.Name.LocalName) is { } s && s.Owner != element.Name.LocalName).ToList();
            if (attributes.Count + properties.Count == 0 || NativeControls.ApplicationType(element.Name.Namespace, element.Name.LocalName) is not { } type) continue;
            var own = bases(type);
            if (own.Length == 0) continue;

            if (attributes.Any(a => Inherited(a.Name.LocalName, Space(a), own) != null))
            {
                /* in their order: the first attribute may have to be set first (WinUi2.Kind) */
                var all = new List<XAttribute>();
                foreach (var a in element.Attributes())
                {
                    var member = attributes.Contains(a) ? Inherited(a.Name.LocalName, Space(a), own) : null;
                    if (member == null) all.Add(new XAttribute(a));
                    else if (element.Attribute(member) == null && all.All(x => x.Name != member)) all.Add(new XAttribute(member, a.Value));
                }
                element.ReplaceAttributes(all);
            }
            foreach (var p in properties)
                if (Inherited(p.Name.LocalName, p.Name.NamespaceName, own) is { } member) p.Name = element.Name.Namespace + (element.Name.LocalName + "." + member);
        }
    }

    /* a base class in another namespace than the element's is written with a prefix (controls:TrendingCollection.ItemTemplate) */
    static string? Space(XAttribute a) => a.Name.Namespace == XNamespace.None ? null : a.Name.NamespaceName;

    static (string Owner, string Member)? Split(string name) =>
        XmlConvert.DecodeName(name) is { } n && n.LastIndexOf('.') is > 0 and var dot ? (n[..dot], n[(dot + 1)..]) : null;

    /* the member's own name, when its owner is one of the bases; ns: the owner's namespace where the file has it */
    static string? Inherited(string name, string? ns, string[] own)
    {
        if (Split(name) is not { } s) return null;
        foreach (var b in own)
        {
            /* the last dot before a generic type's arguments */
            var arguments = b.IndexOf('<');
            var dot = (arguments < 0 ? b : b[..arguments]).LastIndexOf('.');
            if (b[(dot + 1)..] == s.Owner && (ns == null || !ns.StartsWith("using:", StringComparison.Ordinal) || dot < 0 || ns["using:".Length..] == b[..dot])) return s.Member;
        }
        return null;
    }
}
