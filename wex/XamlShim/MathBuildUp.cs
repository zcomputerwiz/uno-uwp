// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Linearly typed mathematics (x^2, 1/x, sin(x)) built up to MathML as Windows' rich edit control gives it. Uno keeps what
// is typed into a mathematics document as one row of single characters and hands that out as MathML, which the
// Calculator's graph engine refuses. The rules and the exact output were measured on Windows 11 through the rich edit
// control's Text Object Model (ITextRange2.BuildUpMath, GetText2 with tomConvertMathML); the self-test holds them.
using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace XamlShim.Abi;

static class MathBuildUp
{
    /* an element of the result: a token (Children null) or a structure */
    sealed record Node(string Name, string Text, List<Node>? Children, string Attributes = "");

    /* an element of the input row: a character of a token, or a structure that is built already */
    readonly record struct Item(char Kind, string Text, Node? Built)
    {
        public bool Is(char c) => Kind == 'o' && Text.Length == 1 && Text[0] == c;
    }

    const string Functions = " sin cos tan sec csc cot sinh cosh tanh sech csch coth asin acos atan asec acsc acot " +
                             "arcsin arccos arctan arcsec arccsc arccot log ln exp ";

    /* the document's MathML with its linear parts built up; the text unchanged when it is not MathML */
    public static string Convert(string mathML)
    {
        if (mathML.Length == 0) return mathML;
        XElement root;
        try { root = XElement.Parse(mathML, LoadOptions.PreserveWhitespace); }
        catch (System.Xml.XmlException) { return mathML; }
        if (root.Name.LocalName != "math") return mathML;
        var children = root.Elements().ToList();
        if (children is [{ Name.LocalName: "mrow" } only]) children = only.Elements().ToList();
        var text = new StringBuilder("<mml:math xmlns:mml=\"http://www.w3.org/1998/Math/MathML\" display=\"block\">");
        foreach (var node in Row(children)) Write(text, node);
        return text.Append("</mml:math>").ToString();
    }

    static List<Node> Row(IEnumerable<XElement> elements)
    {
        var items = new List<Item>();
        foreach (var e in elements)
        {
            string name = e.Name.LocalName;
            if (name is "mi" or "mn" or "mo" or "mtext")
            {
                var value = e.Value;
                if (name == "mi" && new StringInfo(value).LengthInTextElements > 1) items.Add(new Item('n', value, null));
                else
                    foreach (var rune in value.EnumerateRunes())
                        items.Add(new Item(name == "mi" ? 'l' : Rune.IsDigit(rune) ? 'd' : 'o', rune.ToString(), null));
            }
            else if (name == "mrow" && !e.HasAttributes) items.Add(new Item('s', "", Group(Row(e.Elements()))));
            else items.Add(new Item('s', "", Structure(e)));
        }
        return new Parser(items).Row(null);
    }

    /* a structure the document has already: its arguments are rows of their own */
    static Node Structure(XElement e)
    {
        var attributes = string.Concat(e.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName is not
            ("mathcolor" or "mathbackground" or "mathsize" or "mathvariant")).Select(a => $" {a.Name.LocalName}=\"{Escape(a.Value)}\""));
        var children = e.Elements().Select(c => c.Name.LocalName is "mtr" or "mtd" or "none" or "mprescripts"
            ? Structure(c) : Group(Row(c.Name.LocalName == "mrow" ? c.Elements() : [c]))).ToList();
        return new Node(e.Name.LocalName, "", children, attributes);
    }

    /* an argument: one character stands alone, anything else is a row */
    static Node Group(List<Node> nodes) =>
        nodes is [{ Children: null } one] && new StringInfo(one.Text).LengthInTextElements == 1 ? one : new Node("mrow", "", nodes);

    static Node Token(string name, string text) => new(name, text, null);
    static Node Make(string name, params Node[] children) => new(name, "", [.. children]);

    sealed class Parser(List<Item> items)
    {
        int at;

        bool End => at >= items.Count;
        Item Here => at < items.Count ? items[at] : default;
        bool HereIs(char c) => !End && items[at].Is(c);

        /* up to the closing character (which stays), or to the end */
        public List<Node> Row(char? closing)
        {
            var row = new List<Node>();
            while (!End && !(closing is { } c && HereIs(c)))
            {
                int before = at;
                var operand = Operand(closing, out bool parenthesized);
                while (HereIs('/'))
                {
                    at++;
                    var numerator = Argument(operand, parenthesized);
                    var denominator = new List<Node>();
                    if (Sign() is { } sign) denominator.Add(sign);
                    bool signed = denominator.Count > 0;
                    denominator.AddRange(Operand(closing, out parenthesized));
                    operand = [Make("mfrac", numerator, Argument(denominator, parenthesized && !signed))];
                    parenthesized = false;
                }
                row.AddRange(operand);
                if (HereIs(' ')) at++;   /* a space ends an operand and is not part of the mathematics */
                else if (at == before) { row.Add(Operator(Here.Text)); at++; }
            }
            return row;
        }

        /* the argument of a structure: parentheses around all of it only group it */
        static Node Argument(List<Node> nodes, bool parenthesized) =>
            parenthesized && nodes is [{ Children: [var content] }] ? content : Group(nodes);

        Node? Sign()
        {
            if (!HereIs('-') && !HereIs('+') && !HereIs('−')) return null;
            var sign = Operator(Here.Text);
            at++;
            return sign;
        }

        /* consecutive factors, as a numerator or denominator takes them: 2x, 2(x+1), sin(x) */
        List<Node> Operand(char? closing, out bool parenthesized)
        {
            var nodes = new List<Node>();
            int factors = 0;
            parenthesized = false;
            while (!End && !(closing is { } c && HereIs(c)))
            {
                int count = nodes.Count;
                bool group = Factor(nodes, closing, '\0');
                if (nodes.Count == count) break;
                parenthesized = group && ++factors == 1 && count == 0;
            }
            return nodes;
        }

        /* one factor with its scripts; within: the script marker whose argument this is, or ( for no scripts. True for ( ) without scripts */
        bool Factor(List<Node> nodes, char? closing, char within)
        {
            var item = Here;
            Node @base;
            bool group = false;
            if (item.Kind == 's') { @base = item.Built!; at++; }
            else if (item.Kind == 'd')
            {
                @base = Token("mn", Digits());
                /* 12.5 is 12 . 5 on Windows */
                if (HereIs('.') && at + 1 < items.Count && items[at + 1].Kind == 'd')
                {
                    nodes.Add(@base);
                    nodes.Add(Operator("."));
                    at++;
                    @base = Token("mn", Digits());
                }
            }
            else if (item.Kind is 'l' or 'n')
            {
                if (Function(nodes, closing)) return false;
                @base = Token("mi", item.Text);
                at++;
            }
            else if (item.Is('√'))
            {
                at++;
                bool parenthesized = false;
                var radicand = within == '\0' ? Operand(closing, out parenthesized) : ScriptArgument(closing, within, out parenthesized);
                @base = Make("msqrt", Argument(radicand, parenthesized));
                nodes.Add(@base);
                return false;
            }
            else if (item.Kind == 'o' && Closing(item.Text[0]) is { } close && !(close == '|' && closing == '|') && Find(close) > at)
            {
                at++;
                var content = Row(close);
                at++;
                var attributes = item.Is('(') ? "" : $" open=\"{item.Text}\" close=\"{close}\"";
                @base = new Node("mfenced", "", [Group(content)], attributes);
                group = item.Is('(');
            }
            else if (item.Kind == 'o' && (item.Is('^') || item.Is('_'))) @base = Make("mrow");
            else return false;
            var scripted = Scripts(@base, closing, within);
            nodes.Add(scripted);
            return group && ReferenceEquals(scripted, @base);
        }

        string Digits()
        {
            var text = new StringBuilder();
            while (Here.Kind == 'd') { text.Append(Here.Text); at++; }
            return text.ToString();
        }

        static char? Closing(char open) => open switch { '(' => ')', '[' => ']', '{' => '}', '|' => '|', _ => null };

        /* the place of the bracket that closes the one here, -1 without one */
        int Find(char close)
        {
            var open = Here.Text[0];
            int depth = 0;
            for (int i = at + 1; i < items.Count; i++)
            {
                if (items[i].Is(close) && depth-- == 0) return i;
                if (open != close && items[i].Is(open)) depth++;
            }
            return -1;
        }

        Node Scripts(Node @base, char? closing, char within)
        {
            Node? below = null, above = null;
            while (true)
            {
                if (!End && Here.Kind == 'o' && Superscript(Here.Text[0]) is { } digit && above == null)
                {
                    var digits = new StringBuilder();
                    while (!End && Here.Kind == 'o' && Superscript(Here.Text[0]) is { } next) { digits.Append(next); at++; }
                    above = Group([Token("mn", digits.ToString())]);
                }
                else if (HereIs('^') && above == null && within is '\0' or '^' || HereIs('_') && below == null && within is '\0' or '_')
                {
                    var marker = Here.Text[0];
                    at++;
                    var argument = Argument(ScriptArgument(closing, marker, out bool parenthesized), parenthesized);
                    if (marker == '^') above = argument; else below = argument;
                }
                else break;
            }
            if (below == null && above == null) return @base;
            var row = @base is { Name: "mrow" } ? @base : Group([@base]);
            return below == null ? Make("msup", row, above!) : above == null ? Make("msub", row, below) : Make("msubsup", row, below, above);
        }

        static char? Superscript(char c) => c switch
        {
            '¹' => '1', '²' => '2', '³' => '3', '⁰' => '0', >= '⁴' and <= '⁹' => (char)('4' + c - '⁴'), _ => null,
        };

        /* x^2y takes 2y, x^-1 its sign, x^(a+b) the group; an opening bracket after something else starts a new factor */
        List<Node> ScriptArgument(char? closing, char marker, out bool parenthesized)
        {
            var nodes = new List<Node>();
            parenthesized = false;
            if (Sign() is { } sign) nodes.Add(sign);
            while (!End && !(closing is { } c && HereIs(c)) && !HereIs('^') && !HereIs('_'))
            {
                bool bracket = Here.Kind == 'o' && Closing(Here.Text[0]) != null;
                int count = nodes.Count;
                if (bracket && count > (nodes is [{ Name: "mo" }] ? 1 : 0)) break;
                bool group = Factor(nodes, closing, marker);
                if (nodes.Count == count) break;
                if (bracket) { parenthesized = group && count == 0; break; }
            }
            return nodes;
        }

        /* a run of letters that is a function's name, before ( or a space or a script: sin(x), sin 2x, sin^2(x) */
        bool Function(List<Node> nodes, char? closing)
        {
            if (Here.Kind == 'l' && at > 0 && items[at - 1].Kind == 'l') return false;
            int end = at;
            var name = new StringBuilder();
            if (Here.Kind == 'n') name.Append(items[end++].Text);
            else while (end < items.Count && items[end].Kind == 'l') name.Append(items[end++].Text);
            if (end >= items.Count || !Functions.Contains($" {name} ")) return false;
            if (!items[end].Is('(') && !items[end].Is(' ') && !items[end].Is('^') && !items[end].Is('_')) return false;
            at = end;
            var function = Token("mi", name.ToString());
            var scripted = Scripts(function, closing, '\0');
            if (HereIs('⁡')) at++;
            if (HereIs(' ')) at++;
            var argument = new List<Node>();
            if (HereIs('(')) Factor(argument, null, '(');   /* its scripts belong to the whole: sin(x)^2 */
            else
            {
                if (Sign() is { } sign) argument.Add(sign);
                argument.AddRange(Operand(closing, out _));
            }
            var applied = Make("mrow", Group([scripted]), Token("mo", "⁡"), Group(argument));
            nodes.Add(Scripts(applied, closing, '\0') is { Name: not "mrow" } power
                      ? power with { Children = [Make("mrow", applied), .. power.Children!.Skip(1)] } : applied);
            return true;
        }

        static Node Operator(string text) => text switch
        {
            "-" => Token("mo", "−"),
            "*" => Token("mo", "∗"),
            "÷" => Token("mi", text),
            _ => Token("mo", text),
        };
    }

    static void Write(StringBuilder text, Node node)
    {
        text.Append("<mml:").Append(node.Name).Append(node.Attributes);
        if (node.Children is { Count: 0 }) { text.Append("/>"); return; }
        text.Append('>');
        if (node.Children == null) text.Append(Escape(node.Text));
        else foreach (var child in node.Children) Write(text, child);
        text.Append("</mml:").Append(node.Name).Append('>');
    }

    /* Windows writes everything but plain ASCII as a hexadecimal reference; the Calculator looks for >&#x3E;< */
    static string Escape(string value)
    {
        var text = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
            if (rune.Value is '<' or '>' or '&' or '"' || rune.Value >= 0x7f) text.Append($"&#x{rune.Value:X};");
            else text.Append((char)rune.Value);
        return text.ToString();
    }
}
