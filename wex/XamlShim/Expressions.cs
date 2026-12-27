// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Expression animations of Windows.UI.Composition that Uno's compositor does not take as they are:
//   Expressions        a text with Lerp, &&, || or ! is written with what Uno's parser knows (a + (b - a) * t; a ? b : False), and so is a member of what stands
//                      in parentheses, ((a.Offset + b.Offset).X becomes a.Offset.X + b.Offset.X); the rest as it was
//   ElementPlaces      the visual of an element of XAML: its Offset has the place that the layout gives it on Windows, which Uno keeps for itself. In a formula
//                      it is added, v.Offset becomes (v.Offset + v__place.Offset)
//   AnimatedProperties an animation of a property that Uno has, but does not animate (the size of a rounded rectangle that clips a visual), runs on a
//                      property set of its own, and each value goes to the object
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

static class Expressions
{
    /* the application reads back what it wrote */
    static readonly ConditionalWeakTable<object, string> given = new();

    /* PLACED: the names that stand for visuals of elements */
    internal static string ForUno(string text, IReadOnlySet<string>? placed = null)
    {
        if (placed == null && !text.Contains("&&") && !text.Contains("||") && !text.Contains('!') && !text.Contains(").") && !text.Contains("lerp", StringComparison.OrdinalIgnoreCase)) return text;
        if (new Parser(text, placed).Whole() is { } known) return known;
        Ccw.Log($"expression not read: \"{text}\"");
        return text;
    }

    internal static void Remember(object animation, string text) => given.AddOrUpdate(animation, text);
    internal static string? Given(object animation) => given.TryGetValue(animation, out var text) ? text : null;

    /* the expression language, by its published description: only what has to be written differently is looked at */
    sealed class Parser
    {
        readonly List<string> tokens = [];
        int at;

        readonly IReadOnlySet<string>? placed;

        internal Parser(string text, IReadOnlySet<string>? placed)
        {
            this.placed = placed;
            for (var i = 0; i < text.Length;)
            {
                var c = text[i];
                var from = i;
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (char.IsLetter(c) || c == '_') while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                else if (char.IsDigit(c) || c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1]))
                {
                    while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                    if (i < text.Length && text[i] is 'f' or 'F') i++;
                }
                else i += i + 1 < text.Length && text.Substring(i, 2) is "&&" or "||" or "<=" or ">=" or "==" or "!=" ? 2 : 1;
                tokens.Add(text[from..i]);
            }
        }

        string Next => at < tokens.Count ? tokens[at] : "";
        bool Take(string token) { if (Next != token) return false; at++; return true; }
        void Need(string token) { if (!Take(token)) throw new FormatException(); }

        /* A piece of the text. Component gives the text of one component (X, Y, Z, W) of a piece that is a vector, null for a number; what is not known to be
         * either (a parameter by its name, a function that may give both) is taken for a vector where one is added to it, and for nothing where it is multiplied. */
        readonly record struct Piece(string Text, bool? Vector, Func<string, string>? Component)
        {
            internal static Piece Number(string text) => new(text, false, null);
            internal string Of(string component) => Component?.Invoke(component) ?? throw new FormatException();
        }

        /* null: not an expression this reads */
        internal string? Whole()
        {
            try { var all = Choice(); return at == tokens.Count ? all.Text : null; }
            catch (FormatException) { return null; }
        }

        Piece Choice()
        {
            var condition = Or();
            if (!Take("?")) return condition;
            var yes = Choice();
            Need(":");
            var no = Choice();
            return new($"({condition.Text} ? {yes.Text} : {no.Text})", yes.Vector ?? no.Vector, c => $"({condition.Text} ? {yes.Of(c)} : {no.Of(c)})");
        }

        Piece Or()
        {
            var left = And();
            while (Take("||")) left = Piece.Number($"({left.Text} ? True : {And().Text})");
            return left;
        }

        Piece And()
        {
            var left = Operators();
            while (Take("&&")) left = Piece.Number($"({left.Text} ? {Operators().Text} : False)");
            return left;
        }

        /* arithmetic and comparisons keep their order */
        Piece Operators()
        {
            var pieces = new List<Piece> { One() };
            var operations = new List<string>();
            while (Next is "+" or "-" or "*" or "/" or "%" or "<" or ">" or "<=" or ">=" or "==" or "!=")
            {
                operations.Add(tokens[at++]);
                pieces.Add(One());
            }
            if (operations.Count == 0) return pieces[0];
            string Join(Func<int, string> text)
            {
                var all = new StringBuilder(text(0));
                for (var i = 0; i < operations.Count; i++) all.Append(' ').Append(operations[i]).Append(' ').Append(text(i + 1));
                return all.ToString();
            }
            var written = Join(i => pieces[i].Text);
            if (operations.Any(o => o is not ("+" or "-" or "*" or "/"))) return Piece.Number(written);
            var vector = pieces.Any(q => q.Vector == true) ? true : pieces.All(q => q.Vector == false) ? false : (bool?)null;
            /* each number of a product stays one, each vector gives its component */
            return new(written, vector, vector == false ? null : c => Join(i =>
            {
                var factor = i > 0 && operations[i - 1] is "*" or "/" || i < operations.Count && operations[i] is "*" or "/";
                return pieces[i].Vector == false ? factor ? pieces[i].Text : throw new FormatException()
                    : pieces[i].Vector == null && factor ? throw new FormatException() : pieces[i].Of(c);
            }));
        }

        Piece One()
        {
            if (Take("!")) return Piece.Number($"({One().Text} ? False : True)");
            if (Take("-")) { var of = One(); return new("-" + of.Text, of.Vector, of.Component == null ? null : c => "-" + of.Of(c)); }
            if (Take("+")) return One();
            if (Take("("))
            {
                var inner = Choice();
                Need(")");
                return Members(new($"({inner.Text})", inner.Vector, inner.Component == null ? null : c => $"({inner.Of(c)})"), false);
            }
            var token = Next;
            if (token.Length == 0 || !(char.IsLetterOrDigit(token[0]) || token[0] is '_' or '.')) throw new FormatException();
            at++;
            return char.IsDigit(token[0]) || token[0] == '.' ? Piece.Number(token) : Members(new(token, null, c => token + "." + c), true);
        }

        /* properties of composition objects that are vectors */
        static readonly HashSet<string> vectors = new(StringComparer.OrdinalIgnoreCase)
        {
            "AnchorPoint", "CenterPoint", "MaxPosition", "MinPosition", "NaturalRestingPosition", "Offset", "Position", "PositionInertiaDecayRate", "PositionVelocityInPixelsPerSecond",
            "RelativeOffsetAdjustment", "RelativeSizeAdjustment", "RotationAxis", "Scale", "Size", "Translation",
        };

        /* .X, and calls. NAME: a name so far, or members of one, which Uno's parser reads itself */
        Piece Members(Piece value, bool name)
        {
            while (true)
            {
                if (Take("."))
                {
                    var member = Next;
                    if (member.Length == 0 || !(char.IsLetter(member[0]) || member[0] == '_')) throw new FormatException();
                    at++;
                    var component = member.Length == 1 && member[0] is 'X' or 'Y' or 'Z' or 'W' or 'x' or 'y' or 'z' or 'w';
                    if (name && placed?.Contains(value.Text) == true && member.Equals("Offset", StringComparison.OrdinalIgnoreCase))
                    {
                        string own = value.Text + ".Offset", place = value.Text + ElementPlaces.Suffix + ".Offset";
                        value = new($"({own} + {place})", true, c => $"({own}.{c} + {place}.{c})");
                        name = false;
                    }
                    else if (name)
                    {
                        var text = value.Text + "." + member;
                        value = component ? Piece.Number(text) : new(text, vectors.Contains(member) ? true : null, c => text + "." + c);
                    }
                    else value = component && value.Vector != false ? Piece.Number(value.Of(member)) : throw new FormatException();
                }
                else if (Take("("))
                {
                    var arguments = new List<Piece>();
                    if (!Take(")"))
                    {
                        do arguments.Add(Choice()); while (Take(","));
                        Need(")");
                    }
                    value = Call(value.Text, arguments);
                    name = false;
                }
                else return value;
            }
        }

        static Piece Call(string function, List<Piece> arguments)
        {
            if (function.Equals("Lerp", StringComparison.OrdinalIgnoreCase) && arguments.Count == 3)
            {
                Piece from = arguments[0], to = arguments[1], by = arguments[2];
                string Between(string a, string b) => $"(({a}) + (({b}) - ({a})) * ({by.Text}))";
                return new(Between(from.Text, to.Text), from.Vector ?? to.Vector, c => Between(from.Of(c), to.Of(c)));
            }
            var text = $"{function}({string.Join(", ", arguments.Select(a => a.Text))})";
            /* a vector made of its components */
            if (function.Length == 7 && function.StartsWith("Vector", StringComparison.OrdinalIgnoreCase) && function[6] - '0' == arguments.Count)
                return new(text, true, c => "XYZW".IndexOf(char.ToUpperInvariant(c[0])) is var i && i < arguments.Count ? $"({arguments[i].Text})" : throw new FormatException());
            return new(text, null, null);
        }
    }
}
/* this.Target in a formula: Uno finds the object, but does not hear when a value of it changes, and the formula keeps the result of its start. It gets the
 * object under a name while the animation is started, as an application would refer to it; Uno takes a copy of an expression at its start. A formula that reads
 * the property it is for stays as it is: hearing of its own result, it would never end. */
readonly ref partial struct OwnTarget
{
    internal const string Reference = "this__target";
    [System.Text.RegularExpressions.GeneratedRegex(@"\bthis\s*\.\s*target\b(?:\s*\.\s*(\w+))?",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Pattern();
    readonly Muc.ExpressionAnimation? animation;
    readonly string text;

    OwnTarget(Muc.ExpressionAnimation animation, string text) { this.animation = animation; this.text = text; }

    internal static OwnTarget Name(Muc.CompositionAnimation started, Muc.CompositionObject target, string property)
    {
        if (started is not Muc.ExpressionAnimation animation || animation.Expression is not { } text || !text.Contains("target", StringComparison.OrdinalIgnoreCase)) return default;
        var uses = Pattern().Matches(text);
        var own = property.Split('.')[0];
        if (uses.Count == 0 || uses.Any(m => m.Groups[1].Value.Equals(own, StringComparison.OrdinalIgnoreCase))) return default;
        var result = new OwnTarget(animation, text);
        animation.SetReferenceParameter(Reference, target);
        animation.Expression = Pattern().Replace(text, m => m.Groups[1].Success ? $"{Reference}.{m.Groups[1].Value}" : Reference);
        return result;
    }

    public void Dispose()
    {
        if (animation == null) return;
        animation.Expression = text;
        animation.SetReferenceParameter(Reference, animation);     /* Uno cannot take a name back: something that does not keep the target alive */
    }
}

static class AnimatedProperties
{
    const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly FieldInfo? animations = typeof(Muc.CompositionObject).GetField("_animations", inside);
    static readonly EventInfo? frame = typeof(Muc.CompositionAnimation).GetEvent("AnimationFrame", inside);
    static readonly MethodInfo? animatable = typeof(Muc.CompositionObject).GetMethod("GetAnimatableProperty", inside, [typeof(string), typeof(string)]);
    /* for a class, the properties that Uno neither animates nor reads in an expression (all of a rounded rectangle's) */
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, PropertyInfo[]> missing = new();
    static readonly ConditionalWeakTable<Muc.CompositionObject, object> shown = new();

    static PropertyInfo[] Missing(Muc.CompositionObject target) => animatable == null || target is Muc.CompositionPropertySet ? [] : missing.GetOrAdd(target.GetType(), type =>
        [.. type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 &&
            (p.PropertyType == typeof(float) || p.PropertyType == typeof(System.Numerics.Vector2) || p.PropertyType == typeof(System.Numerics.Vector3) || p.PropertyType == typeof(Windows.UI.Color))).Where(p =>
        {
            try { p.GetValue(target); }
            catch (TargetInvocationException) { return false; }   /* not implemented at all (Visual.RelativeOffsetAdjustment) */
            try { animatable.Invoke(target, [p.Name, ""]); return false; }
            catch (TargetInvocationException) { return true; }
        })]);

    /* Uno looks a property that it does not know up in the object's own property set: the missing ones are put there with their values, before an animation is started
     * on the object or refers to it. */
    internal static void Show(Muc.CompositionObject target)
    {
        if (Missing(target) is not { Length: > 0 } properties || !shown.TryAdd(target, target)) return;
        foreach (var p in properties) Put(target.Properties, p.Name, p.GetValue(target));
    }

    /* a value that the application sets; an animation of the whole property ends with it (Uno's set does that) */
    internal static void Written(Muc.CompositionObject target, string name, object? value)
    {
        if (shown.TryGetValue(target, out _) && Missing(target).Any(p => p.Name == name)) Put(target.Properties, name, value);
    }

    internal static void Put(Muc.CompositionPropertySet set, string name, object? value)
    {
        switch (value)
        {
            case float v: set.InsertScalar(name, v); break;
            case System.Numerics.Vector2 v: set.InsertVector2(name, v); break;
            case System.Numerics.Vector3 v: set.InsertVector3(name, v); break;
            case Windows.UI.Color v: set.InsertColor(name, v); break;
        }
    }

    internal static object? Get(Muc.CompositionPropertySet set, string name, Type type)
    {
        if (type == typeof(float)) return set.TryGetScalar(name, out var v) == Muc.CompositionGetValueStatus.Succeeded ? v : null;
        if (type == typeof(System.Numerics.Vector2)) return set.TryGetVector2(name, out var v) == Muc.CompositionGetValueStatus.Succeeded ? v : null;
        if (type == typeof(System.Numerics.Vector3)) return set.TryGetVector3(name, out var v) == Muc.CompositionGetValueStatus.Succeeded ? v : null;
        if (type != typeof(Windows.UI.Color)) return null;
        return set.TryGetColor(name, out var c) == Muc.CompositionGetValueStatus.Succeeded ? c : null;
    }

    /* the animation on the property set, each value of it given to the object; false when Uno animates the property itself. Asked before Uno's own start, which
     * drops the error of the first value: the next change of what the animation refers to then failed in the application's call. */
    internal static bool Start(Muc.CompositionObject target, string name, Muc.CompositionAnimation animation)
    {
        var whole = name.Split('.')[0];
        if (animations == null || frame == null || Missing(target).FirstOrDefault(p => p.Name.Equals(whole, StringComparison.OrdinalIgnoreCase)) is not { } property) return false;
        Show(target);
        var set = target.Properties;
        void Copy()
        {
            if (Get(set, whole, property.PropertyType) is { } value && !value.Equals(property.GetValue(target))) property.SetValue(target, value);
        }
        Run(set, name, animation, Copy);
        return true;
    }

    /* an animation of a value in a property set; each value is told, the first one at once */
    internal static void Run(Muc.CompositionPropertySet set, string name, Muc.CompositionAnimation animation, Action tell)
    {
        set.StartAnimation(name, animation);
        tell();
        /* the running one, a copy of an expression animation; it told the set first */
        if (animations?.GetValue(set) is Dictionary<string, Muc.CompositionAnimation> running && running.TryGetValue(name, out var started))
        {
            Action<Muc.CompositionAnimation> told = _ => tell();
            frame!.GetAddMethod(true)!.Invoke(started, [told]);
            /* one that is started again elsewhere is the same object */
            if (started is Muc.KeyFrameAnimation keys) Internals.AddStopped(keys, Ended);
            void Ended(object? sender, EventArgs e)
            {
                Internals.RemoveStopped((Muc.KeyFrameAnimation)sender!, Ended);
                frame.GetRemoveMethod(true)!.Invoke(sender, [told]);
            }
            AnimationFrames.Drive(started, set);
        }
    }

    internal static void Stop(Muc.CompositionObject target, string name)
    {
        if (shown.TryGetValue(target, out _)) target.Properties.StopAnimation(name);
    }
}

/* The visuals that applications got from ElementCompositionPreview.GetElementVisual, and the places of their elements for formulas. An application that asks for
 * the place of an element in another one adds the offsets of the visuals between them. */
static class ElementPlaces
{
    internal const string Suffix = "__place";
    static readonly ConditionalWeakTable<Muc.Visual, WeakReference<Microsoft.UI.Xaml.UIElement>> elements = new();
    static readonly ConditionalWeakTable<Muc.Visual, Muc.CompositionPropertySet> places = new();
    static readonly ConditionalWeakTable<Muc.CompositionAnimation, HashSet<string>> placed = new();

    internal static void Remember(Muc.Visual visual, Microsoft.UI.Xaml.UIElement element) => elements.AddOrUpdate(visual, new(element));

    static Muc.CompositionPropertySet? Of(Muc.Visual visual)
    {
        if (places.TryGetValue(visual, out var known)) return known;
        if (!elements.TryGetValue(visual, out var weak) || !weak.TryGetTarget(out var element)) return null;
        var set = visual.Compositor.CreatePropertySet();
        var last = element.ActualOffset;
        set.InsertVector3("Offset", last);
        if (element is Microsoft.UI.Xaml.FrameworkElement f)
            f.LayoutUpdated += (_, _) => { if (element.ActualOffset != last) set.InsertVector3("Offset", last = element.ActualOffset); };
        places.Add(visual, set);
        return set;
    }

    /* a reference of an animation by its name; the formula of an expression is written anew when the first visual of an element comes under that name */
    internal static void Refer(Muc.CompositionAnimation animation, string name, Muc.CompositionObject source)
    {
        AnimatedProperties.Show(source);
        animation.SetReferenceParameter(name, source);
        if (animation is not Muc.ExpressionAnimation expression) return;
        var names = placed.GetValue(animation, static _ => []);
        if (source is Muc.Visual visual && Of(visual) is { } place)
        {
            animation.SetReferenceParameter(name + Suffix, place);
            if (!names.Add(name)) return;
        }
        else if (!names.Remove(name)) return;
        if (Expressions.Given(animation) is { } text) expression.Expression = Expressions.ForUno(text, names);
    }

    internal static IReadOnlySet<string>? Names(Muc.CompositionAnimation animation) => placed.TryGetValue(animation, out var names) && names.Count > 0 ? names : null;
}

public unsafe partial class UI_Composition_Compositor
{
    int IUI_Composition_ICompositor_Abi.CreateExpressionAnimationWithExpression(IntPtr expression, IntPtr* result)
    {
        var text = HString.Read(expression);
        var animation = ((Muc.Compositor)UnoObject!).CreateExpressionAnimation(Expressions.ForUno(text));
        Expressions.Remember(animation, text);
        *result = Boxing.BoxAs(animation, Iids.UI_Composition_IExpressionAnimation);
        return 0;
    }
}

public unsafe partial class UI_Composition_ExpressionAnimation
{
    int IUI_Composition_IExpressionAnimation_Abi.get_Expression(IntPtr* result)
    {
        *result = HString.Create(Expressions.Given(UnoObject!) ?? ((Muc.ExpressionAnimation)UnoObject!).Expression);
        return 0;
    }

    int IUI_Composition_IExpressionAnimation_Abi.put_Expression(IntPtr value)
    {
        var text = HString.Read(value);
        Expressions.Remember(UnoObject!, text);
        var animation = (Muc.ExpressionAnimation)UnoObject!;
        animation.Expression = Expressions.ForUno(text, ElementPlaces.Names(animation));
        return 0;
    }
}
