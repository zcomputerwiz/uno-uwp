// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows' icon fonts have some symbols under two numbers, of which the open fonts that stand in for them (Uno's, Seagull Fluent Icons) have only
// one: the bold pause symbol of Media Player's button is U+E62E and U+F8AE. A font that has the one and lacks the other draws it for both. The text
// of the element stays what the application wrote. An entry here needs two shapes that are the same on Windows (compared by their area).
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Uno.UI.Composition.Drawing;

namespace XamlShim.Abi;

sealed class IconAliasFont : IFont
{
    static readonly (char Missing, char Same)[] aliases = [('\uE62E', '\uF8AE')];

    readonly IFont font;
    readonly (char Missing, char Same)[] used;

    IconAliasFont(IFont font, (char, char)[] used) => (this.font, this.used) = (font, used);

    /* the font itself when there is nothing to add to it */
    [return: NotNullIfNotNull(nameof(font))]
    public static IFont? For(IFont? font)
    {
        if (font is null or IconAliasFont) return font;
        var used = aliases.Where(a => !font.ContainsGlyph(a.Missing) && font.ContainsGlyph(a.Same)).ToArray();
        return used.Length == 0 ? font : new IconAliasFont(font, used);
    }

    int Drawn(int codepoint)
    {
        foreach (var (missing, same) in used) if (codepoint == missing) return same;
        return codepoint;
    }

    /* the same length, so that the clusters still point into the application's text */
    ReadOnlySpan<char> Drawn(ReadOnlySpan<char> text)
    {
        char[]? copy = null;
        foreach (var (missing, same) in used)
            for (var i = 0; i < text.Length; i++)
                if (text[i] == missing) (copy ??= text.ToArray())[i] = same;
        return copy ?? text;
    }

    public GlyphRun Shape(ReadOnlySpan<char> text, TextDirection direction, bool enableLigatures = true) => font.Shape(Drawn(text), direction, enableLigatures);
    public GlyphRun Shape(ReadOnlySpan<char> text, TextDirection direction, in ShapingOptions options) => font.Shape(Drawn(text), direction, options);
    public GlyphRun Shape(ReadOnlySpan<char> text, out TextDirection resolvedDirection, bool enableLigatures = true) =>
        font.Shape(Drawn(text), out resolvedDirection, enableLigatures);
    public ushort GetGlyphIndex(int codepoint) => font.GetGlyphIndex(Drawn(codepoint));
    public bool ContainsGlyph(int codepoint) => font.ContainsGlyph(Drawn(codepoint));

    public bool TryGetTable(uint tag, [NotNullWhen(true)] out byte[]? data) => font.TryGetTable(tag, out data);
    public void BuildGlyphRun(IGeometryFactory geometry, ReadOnlySpan<ushort> glyphs, ReadOnlySpan<Vector2> positions, float baselineY, IList<GlyphRunElement> elements) =>
        font.BuildGlyphRun(geometry, glyphs, positions, baselineY, elements);
    public float Ascent => font.Ascent;
    public float Descent => font.Descent;
    public float CapHeight => font.CapHeight;
    public float? UnderlinePosition => font.UnderlinePosition;
    public float? UnderlineThickness => font.UnderlineThickness;
    public float? StrikeoutPosition => font.StrikeoutPosition;
    public float? StrikeoutThickness => font.StrikeoutThickness;
    public float GetGlyphAdvance(ushort glyph) => font.GetGlyphAdvance(glyph);
    public string FamilyName => font.FamilyName;
}
