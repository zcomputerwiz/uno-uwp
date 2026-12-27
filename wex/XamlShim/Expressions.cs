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
