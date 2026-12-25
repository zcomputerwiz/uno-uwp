// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Font family lists. WinUI takes FontFamily="Segoe UI Variable, ms-appx:///Assets/Icons.ttf#Icons" as a run font and its
// fallback: a character the first family lacks comes from the next one that has it, before the system's fallback
// (Snipping Tool's "Press <key> + Shift + S" hint takes its key glyph from the second font). Uno takes one family. The
// XAML loader keeps the first family on the element and registers the later ones here as the application's fallback
// fonts; the font provider below answers a character's fallback from them first, then from Uno's own provider. This
// is per application rather than per run: in practice the later families are an application's own icon fonts, whose
// private-use characters no other font has.

using System.Collections.Concurrent;
using Uno.UI.Composition.Drawing;
using Windows.UI.Text;

namespace XamlShim.Abi;

public sealed class FamilyListFonts : IFontProvider
{
    readonly IFontProvider inner;

    FamilyListFonts(IFontProvider inner) => this.inner = inner;

    /* the Skia provider with the application's family-list fallback in front of its own character fallback */
    public static IFontProvider Create() => new FamilyListFonts(global::Uno.UI.Composition.Skia.SkiaBackend.CreateFontProvider());

    /* registered fallback fonts: a file path and the family named after '#' (null if none), in registration order */
    static readonly List<(string Path, string? Family)> fallbacks = new();
    static readonly ConcurrentDictionary<string, byte[]?> files = new(StringComparer.OrdinalIgnoreCase);

    /* "A, file:///x.ttf#B, C": the first family, the later file: entries registered as fallback fonts; installed
     * families among the later ones are left to the system's fallback */
    public static string FirstFamily(string list)
    {
        var entries = list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length == 0) return list;
        for (var i = 1; i < entries.Length; i++)
        {
            var hash = entries[i].IndexOf('#');
            var uri = hash >= 0 ? entries[i][..hash] : entries[i];
            var family = hash >= 0 ? entries[i][(hash + 1)..] : null;
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || !u.IsFile) continue;
            lock (fallbacks)
            {
                if (fallbacks.Any(f => string.Equals(f.Path, u.LocalPath, StringComparison.OrdinalIgnoreCase) && f.Family == family)) continue;
                fallbacks.Add((u.LocalPath, family));
            }
            Ccw.Log($"font family list: {u.LocalPath}{(family != null ? "#" + family : "")} is a fallback font");
        }
        return entries[0];
    }

    static byte[]? Data(string path) => files.GetOrAdd(path, p =>
    {
        try { return File.ReadAllBytes(p); }
        catch (Exception e) { Ccw.Log($"fallback font {p}: {e.Message}"); return null; }
    });

    /* Uno writes mathematics with the italic letters of the Mathematical Alphanumeric Symbols and looks for a mathematics
     * font by name; without one the system's fallback often has no answer although an installed font has the letters */
    static readonly string[] mathFamilies = ["Cambria Math", "STIX Two Math", "Noto Sans Math", "DejaVu Serif", "DejaVu Sans", "Segoe UI Symbol"];

    static bool IsMath(int codepoint) => codepoint is >= 0x1d400 and <= 0x1d7ff or 0x210e;

    IFont? MathFont(int codepoint, FontWeight weight, FontStretch stretch, FontStyle style, float fontSize)
    {
        foreach (var family in mathFamilies)
            if (inner.MatchFamily(family, weight, stretch, FontStyle.Normal, fontSize) is { } font && font.ContainsGlyph(codepoint)) return font;
        return null;
    }

    async ValueTask<IFont?> MatchMathAsync(int codepoint, FontWeight weight, FontStretch stretch, FontStyle style, float fontSize)
    {
        var font = await inner.MatchCharacterAsync(codepoint, weight, stretch, style, fontSize);
        return font != null && font.ContainsGlyph(codepoint) ? font : MathFont(codepoint, weight, stretch, style, fontSize) ?? font;
    }

    public ValueTask<IFont?> MatchCharacterAsync(int codepoint, FontWeight weight, FontStretch stretch, FontStyle style, float fontSize)
    {
        (string Path, string? Family)[] list;
        lock (fallbacks) list = fallbacks.ToArray();
        foreach (var (path, family) in list)
        {
            if (Data(path) is not { } data) continue;
            var font = inner.CreateFont(data, family, weight, stretch, style, fontSize);
            if (font != null && font.ContainsGlyph(codepoint)) return new ValueTask<IFont?>(font);
        }
        if (IsMath(codepoint)) return MatchMathAsync(codepoint, weight, stretch, style, fontSize);
        return inner.MatchCharacterAsync(codepoint, weight, stretch, style, fontSize);
    }

    public IFont? CreateFont(byte[] data, string? familyNameHint, FontWeight weight, FontStretch stretch, FontStyle style, float fontSize) =>
        IconAliasFont.For(inner.CreateFont(data, familyNameHint, weight, stretch, style, fontSize));

    public IFontFile LoadFontFile(Stream stream) => new FontFile(inner.LoadFontFile(stream));

    /* the fonts of a file (Uno's way for the fonts of a package) with the symbols of IconAliasFont, too */
    sealed class FontFile(IFontFile file) : IFontFile
    {
        public IFont? CreateFont(string? familyNameHint, FontWeight weight, FontStretch stretch, FontStyle style, float fontSize) =>
            IconAliasFont.For(file.CreateFont(familyNameHint, weight, stretch, style, fontSize));
        public void Dispose() => file.Dispose();
    }

    public IFont? MatchFamily(string familyName, FontWeight weight, FontStretch stretch, FontStyle style, float fontSize) =>
        IconAliasFont.For(inner.MatchFamily(familyName, weight, stretch, style, fontSize));

    public async ValueTask<IFont?> MatchFamilyAsync(string familyName, FontWeight weight, FontStretch stretch, FontStyle style, float fontSize) =>
        IconAliasFont.For(await inner.MatchFamilyAsync(familyName, weight, stretch, style, fontSize));

    public IFont GetDefaultFont(FontWeight weight, FontStretch stretch, FontStyle style, float fontSize) =>
        inner.GetDefaultFont(weight, stretch, style, fontSize);
}
