// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Expression animations of Windows.UI.Composition that Uno's compositor does not take as they are:
//   Expressions        a text with Lerp, &&, || or ! is written with what Uno's parser knows (a + (b - a) * t; a ? b : False), the rest as it was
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

    internal static string ForUno(string text)
    {
        if (!text.Contains("&&") && !text.Contains("||") && !text.Contains('!') && !text.Contains("lerp", StringComparison.OrdinalIgnoreCase)) return text;
        var parser = new Parser(text);
        return parser.Whole() ?? text;
    }

    internal static void Remember(object animation, string text) => given.AddOrUpdate(animation, text);
    internal static string? Given(object animation) => given.TryGetValue(animation, out var text) ? text : null;

    /* the expression language, by its published description: only what has to be written differently is looked at */
    sealed class Parser
    {
        readonly List<string> tokens = [];
        int at;

        internal Parser(string text)
        {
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

        /* null: not an expression this reads */
        internal string? Whole()
        {
            try { var all = Choice(); return at == tokens.Count ? all : null; }
            catch (FormatException) { return null; }
        }

        string Choice()
        {
            var condition = Or();
            if (!Take("?")) return condition;
            var yes = Choice();
            Need(":");
            return $"({condition} ? {yes} : {Choice()})";
        }

        string Or()
        {
            var left = And();
            while (Take("||")) left = $"({left} ? True : {And()})";
            return left;
        }

        string And()
        {
            var left = Operators();
            while (Take("&&")) left = $"({left} ? {Operators()} : False)";
            return left;
        }

        /* arithmetic and comparisons keep their order */
        string Operators()
        {
            var all = new StringBuilder(One());
            while (Next is "+" or "-" or "*" or "/" or "%" or "<" or ">" or "<=" or ">=" or "==" or "!=")
            {
                var operation = tokens[at++];
                all.Append(' ').Append(operation).Append(' ').Append(One());
            }
            return all.ToString();
        }

        string One()
        {
            if (Take("!")) return $"({One()} ? False : True)";
            if (Take("-")) return "-" + One();
            if (Take("+")) return One();
            if (Take("(")) { var inner = Choice(); Need(")"); return Members($"({inner})"); }
            var token = Next;
            if (token.Length == 0 || !(char.IsLetterOrDigit(token[0]) || token[0] is '_' or '.')) throw new FormatException();
            at++;
            return char.IsDigit(token[0]) || token[0] == '.' ? token : Members(token);
        }

        /* .X, and calls */
        string Members(string value)
        {
            while (true)
            {
                if (Take("."))
                {
                    var name = Next;
                    if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_')) throw new FormatException();
                    at++;
                    value += "." + name;
                }
                else if (Take("("))
                {
                    var arguments = new List<string>();
                    if (!Take(")"))
                    {
                        do arguments.Add(Choice()); while (Take(","));
                        Need(")");
                    }
                    value = value.Equals("Lerp", StringComparison.OrdinalIgnoreCase) && arguments.Count == 3
                        ? $"(({arguments[0]}) + (({arguments[1]}) - ({arguments[0]})) * ({arguments[2]}))"
                        : $"{value}({string.Join(", ", arguments)})";
                }
                else return value;
            }
        }
    }
}

static class AnimatedProperties
{
    const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly FieldInfo? animations = typeof(Muc.CompositionObject).GetField("_animations", inside);
    static readonly EventInfo? frame = typeof(Muc.CompositionAnimation).GetEvent("AnimationFrame", inside);
    static readonly ConditionalWeakTable<Muc.CompositionObject, Dictionary<string, Muc.CompositionPropertySet>> sets = new();

    /* the animation on a property set with the object's value; false when the object has no such property */
    internal static bool Start(Muc.CompositionObject target, string name, Muc.CompositionAnimation animation)
    {
        var whole = name.Split('.')[0];
        if (animations == null || frame == null || target.GetType().GetProperty(whole, BindingFlags.Instance | BindingFlags.Public) is not { CanWrite: true, CanRead: true } property) return false;
        Stop(target, name);
        /* one set for a property, whose parts may have animations of their own (Size.X, Size.Y) */
        var own = sets.GetOrCreateValue(target);
        if (!own.TryGetValue(whole, out var set))
        {
            set = target.Compositor.CreatePropertySet();
            switch (property.GetValue(target))
            {
                case float v: set.InsertScalar(whole, v); break;
                case System.Numerics.Vector2 v: set.InsertVector2(whole, v); break;
                case System.Numerics.Vector3 v: set.InsertVector3(whole, v); break;
                case Windows.UI.Color v: set.InsertColor(whole, v); break;
                default: return false;
            }
            own[whole] = set;
        }
        void Copy()
        {
            object? value = null;
            if (property.PropertyType == typeof(float)) { if (set.TryGetScalar(whole, out var v) == Muc.CompositionGetValueStatus.Succeeded) value = v; }
            else if (property.PropertyType == typeof(System.Numerics.Vector2)) { if (set.TryGetVector2(whole, out var v) == Muc.CompositionGetValueStatus.Succeeded) value = v; }
            else if (property.PropertyType == typeof(System.Numerics.Vector3)) { if (set.TryGetVector3(whole, out var v) == Muc.CompositionGetValueStatus.Succeeded) value = v; }
            else if (set.TryGetColor(whole, out var v) == Muc.CompositionGetValueStatus.Succeeded) value = v;
            if (value != null && !value.Equals(property.GetValue(target))) property.SetValue(target, value);
        }
        set.StartAnimation(name, animation);
        Copy();
        /* the running one, a copy of an expression animation; it told the set first */
        if (animations.GetValue(set) is Dictionary<string, Muc.CompositionAnimation> running && running.TryGetValue(name, out var started))
            frame.GetAddMethod(true)!.Invoke(started, [(Action<Muc.CompositionAnimation>)(_ => Copy())]);
        return true;
    }

    internal static void Stop(Muc.CompositionObject target, string name)
    {
        if (sets.TryGetValue(target, out var own) && own.TryGetValue(name.Split('.')[0], out var set)) set.StopAnimation(name);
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
        ((Muc.ExpressionAnimation)UnoObject!).Expression = Expressions.ForUno(text);
        return 0;
    }
}
