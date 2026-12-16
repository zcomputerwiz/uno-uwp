// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The colour of typed mathematics. Uno gives every character typed into a mathematics document the colour black
// (MathDocument's _liveStyle), which nobody sees on a dark page; Windows uses the box's own text colour, as Uno does for
// MathML that names none. TextChanging is raised before the box draws the new text: black is taken from the typed tokens
// and from the document's runs there, and the box's Foreground applies.
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Mux = Microsoft.UI.Xaml;
using UnoText = Microsoft.UI.Text;

namespace XamlShim.Abi;

static class LiveMathColor
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    static readonly Type document = typeof(UnoText.RichEditTextDocument);
    static readonly FieldInfo? owner = document.GetField("_owner", Instance);
    static readonly FieldInfo? mathDocument = document.GetField("_mathDocument", Instance);
    static readonly PropertyInfo? formatRuns = document.GetProperty("FormatRuns", Instance);
    static readonly PropertyInfo? liveInput = mathDocument?.FieldType.GetProperty("LiveInputText", Instance);
    static readonly PropertyInfo? atoms = mathDocument?.FieldType.GetProperty("Atoms", Instance);
    static readonly FieldInfo? style = document.Assembly.GetType("Microsoft.UI.Text.MathNode")?.GetField("<Style>k__BackingField", Instance);
    static readonly FieldInfo? styleColor = style?.FieldType.GetField("<Foreground>k__BackingField", Instance);

    static readonly ConditionalWeakTable<Mux.Controls.RichEditBox, object> attached = new();
    static bool failed;

    static bool Available => !failed && owner != null && formatRuns != null && liveInput != null && atoms != null && styleColor != null;

    public static void Attach(UnoText.RichEditTextDocument text)
    {
        if (!Available)
        {
            Ccw.Log("typed mathematics keeps its colour: Uno's document is not the one known here");
            return;
        }
        if (owner!.GetValue(text) is Mux.Controls.RichEditBox box && attached.TryAdd(box, box))
            box.TextChanging += (sender, _) => Clear(sender.TextDocument);
    }

    static bool IsBlack(object? color) => color is Windows.UI.Color { A: 255, R: 0, G: 0, B: 0 };

    static void Clear(UnoText.RichEditTextDocument text)
    {
        if (failed || mathDocument!.GetValue(text) is not { } math || liveInput!.GetValue(math) == null) return;
        try
        {
            foreach (var span in (IEnumerable)atoms!.GetValue(math)!)
            {
                var token = span.GetType().GetProperty("Atom", Instance)!.GetValue(span)!;
                var value = style!.GetValue(token)!;   /* a boxed copy */
                if (!IsBlack(styleColor!.GetValue(value))) continue;
                styleColor.SetValue(value, null);
                style.SetValue(token, value);
            }
            foreach (var run in (IEnumerable)formatRuns!.GetValue(text)!)
            {
                var format = run.GetType().GetField("Format", Instance)!.GetValue(run)!;
                var color = format.GetType().GetField("Foreground", Instance)!;
                if (IsBlack(color.GetValue(format))) color.SetValue(format, null);
            }
        }
        catch (Exception e)
        {
            failed = true;
            Ccw.Log($"typed mathematics keeps its colour: {e.GetType().Name}: {e.Message}");
        }
    }
}
