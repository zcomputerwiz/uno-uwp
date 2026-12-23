// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Forms of markup that Windows reads and Uno's reader refuses, rewritten to forms it takes, before a page is read:
//   <PathGeometry.Figures><PathFigureCollection><PathFigure/>...   a collection written as an element: its items go into the
//                                                                  property itself
//   <KeySpline x:Key="K">0.1,0.9 0.2,1.0</KeySpline>               numbers as text: ControlPoint1 and ControlPoint2
using System.Globalization;
using System.Xml.Linq;

namespace XamlShim.Abi;

static class MarkupShapes
{
    static readonly XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    static readonly HashSet<string> collections = new(StringComparer.Ordinal) { "PathFigureCollection", "PathSegmentCollection" };

    internal static void Rewrite(XElement root)
    {
        foreach (var c in root.Descendants().Where(e => e.Name.Namespace == presentation && collections.Contains(e.Name.LocalName)).ToList())
        {
            /* only as the one value of a property element; a keyed one in a dictionary is an object of its own */
            if (c.Parent is not { } property || !property.Name.LocalName.Contains('.') || property.Elements().Count() != 1 || c.HasAttributes) continue;
            c.ReplaceWith(c.Elements());
        }
        foreach (var k in root.Descendants(presentation + "KeySpline").Where(e => !e.HasElements && e.Value.Trim().Length > 0).ToList())
        {
            var n = k.Value.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (n.Length != 4 || !n.All(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _))) continue;
            k.RemoveNodes();
            k.SetAttributeValue("ControlPoint1", $"{n[0]},{n[1]}");
            k.SetAttributeValue("ControlPoint2", $"{n[2]},{n[3]}");
        }
    }
}
