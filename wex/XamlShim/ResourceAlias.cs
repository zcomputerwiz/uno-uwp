// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// <StaticResource x:Key="A" ResourceKey="B"/> in a resource dictionary inside a page's content: Uno's XAML reader
// knows no StaticResource type, so XbfLoader.AliasResources renames the element to this markup extension (which Uno's
// reader takes in element form), and the entry A gets the value of the resource B from the application's resources, in a
// theme dictionary the one of the same theme.
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

/* <Duration x:Key="K">0:0:0.3</Duration> inside a page's or a template's resources: the value of the framework that the text means */
public sealed class ValueResource : Mux.Markup.MarkupExtension
{
    public string? Type { get; set; }
    public string? Text { get; set; }

    internal static object? Parse(string type, string text)
    {
        var uno = XbfLoader.UnoType(type);
        return uno == null ? null : uno.IsEnum ? Enum.Parse(uno, text, ignoreCase: true) : Mux.Markup.XamlBindingHelper.ConvertValue(uno, text);
    }

    protected override object? ProvideValue() => Type != null && Text != null ? Parse(Type, Text) : null;
}

public sealed class ResourceAlias : Mux.Markup.MarkupExtension
{
    public string? ResourceKey { get; set; }

    /* the name of the theme dictionary the alias is in, if it is in one */
    public string? Theme { get; set; }

    protected override object? ProvideValue()
    {
        if (ResourceKey != null && Mux.Application.Current?.Resources is { } resources &&
            XbfLoader.InTheme(Theme, () => (Theme != null ? XbfLoader.ThemeResource(ResourceKey, Theme) : null) ??
                                           (resources.TryGetValue(ResourceKey, out var value) ? value : null)) is { } found)
            return found;
        Ccw.Log($"resource alias {ResourceKey}: not found in the application's resources");
        return null;
    }
}
