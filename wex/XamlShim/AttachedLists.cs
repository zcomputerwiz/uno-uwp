// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// An attached property of the application that holds a list (<i:Interaction.Behaviors><b:FocusBehavior/>...</i:Interaction.Behaviors>, the
// toolkit's Implicit.ShowAnimations). Uno's reader fills an attached list of a generic type only; these are classes of the application
// (BehaviorCollection), so they were left out of every page: no behavior ran, and a page that connects one (x:Bind on a behavior) broke off
// there. The items are written into a list of the shim's own instead, which the reader can fill; when it is set, each goes into the
// application's list as the XAML framework does it: IXamlMember.GetValue on the element gives the list, IXamlType.AddToVector adds.
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

/* the items of one attached property */
[Mux.Markup.ContentProperty(Name = nameof(Items))]
public class AttachedList : Mux.DependencyObject
{
    public string? Owner { get; set; }
    public string? Member { get; set; }
    public List<object> Items { get; } = new();
}

/* those of an element */
[Mux.Markup.ContentProperty(Name = nameof(Lists))]
public class AttachedListSet : Mux.DependencyObject
{
    public List<object> Lists { get; } = new();
}

public static class AttachedLists
{
    static readonly XNamespace shimNamespace = "using:XamlShim.Abi";

    public static Mux.DependencyProperty ValueProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Value", typeof(AttachedListSet), typeof(AttachedLists), new Mux.PropertyMetadata(null, OnValue));

    public static AttachedListSet? GetValue(Mux.DependencyObject o) => (AttachedListSet?)o.GetValue(ValueProperty);

    public static void SetValue(Mux.DependencyObject o, AttachedListSet? value) => o.SetValue(ValueProperty, value);

    static void OnValue(Mux.DependencyObject o, Mux.DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not AttachedListSet set) return;
        foreach (var list in set.Lists.OfType<AttachedList>())
            if (list is { Owner: { } owner, Member: { } member, Items.Count: > 0 }) NativeControls.AddToAttached(o, owner, member, list.Items);
    }

    /* isList: whether a member of an application's class holds a list (the application's metadata) */
    internal static void Rewrite(XElement root, Func<string, string, bool> isList)
    {
        foreach (var property in root.Descendants().Where(e => e.Name.LocalName.Contains('.')).ToList())
        {
            var dot = property.Name.LocalName.IndexOf('.');
            var owner = property.Name.LocalName[..dot];
            var member = property.Name.LocalName[(dot + 1)..];
            if (property.Parent is not { } element || element.Name.LocalName == owner || member.Contains('.') || !property.HasElements) continue;
            if (NativeControls.ApplicationType(property.Name.Namespace, owner) is not { } type || !isList(type, member)) continue;

            var name = shimNamespace + "AttachedLists.Value";
            var set = element.Element(name)?.Element(shimNamespace + nameof(AttachedListSet));
            if (set == null) element.AddFirst(new XElement(name, set = new XElement(shimNamespace + nameof(AttachedListSet))));
            var items = property.Elements().ToList();
            property.Remove();
            set.Add(new XElement(shimNamespace + nameof(AttachedList), new XAttribute(nameof(AttachedList.Owner), type), new XAttribute(nameof(AttachedList.Member), member), items));
        }
    }
}
