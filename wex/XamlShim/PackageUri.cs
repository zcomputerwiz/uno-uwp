// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// ms-appx:/// names a file of the application's package. Uno resolves it in its own folder (where the shim's assets
// and Uno's fonts are), so the application's package files are given to Uno as file: URIs. The package is the
// folder of the process's executable. A resource with qualifiers (Logo.png stored as Logo.scale-200.png) is found by
// its qualified names, scale 100 first.

namespace XamlShim.Abi;

public static class PackageUri
{
    const string Scheme = "ms-appx://";
    static readonly string root = Path.GetDirectoryName(Environment.ProcessPath) ?? ".";
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> mapped = new(StringComparer.OrdinalIgnoreCase);

    /* the path in the package of an ms-appx:///path or, with the package named, an ms-appx://name/path; or null */
    internal static string? PathOf(string value)
    {
        if (!value.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var slash = value.IndexOf('/', Scheme.Length);
        return slash < 0 ? null : value[(slash + 1)..];
    }

    /* the file: URI of an ms-appx: value's package file (a fragment, #Family of a font, is kept), or null when the
     * value is not ms-appx: or the package has no such file */
    public static string? Map(string? value)
    {
        if (value == null || PathOf(value) is not { } path) return null;
        return mapped.GetOrAdd(value, v =>
        {
            var hash = path.IndexOf('#');
            var fragment = hash >= 0 ? path[hash..] : "";
            var relative = Uri.UnescapeDataString(hash >= 0 ? path[..hash] : path);
            if (Find(relative) is not { } file) return null;
            var uri = new Uri(file).AbsoluteUri + fragment;
            Ccw.Log($"package file {v} is {uri}");
            return uri;
        });
    }

    /* the package's root: the nearest folder at or above the executable's with the package manifest (Snipping Tool runs
     * from SnippingTool\ and its Assets are the package's) */
    static readonly string? packageRoot = FindPackageRoot(root);

    static string? FindPackageRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AppxManifest.xml"))) return dir.FullName;
        return null;
    }

    /* each ms-appx:/// entry of a comma-separated list (a font family list: "Segoe UI Variable, ms-appx:///Assets/Icons.ttf#Icons")
     * mapped, or null when none is */
    public static string? MapList(string? value)
    {
        if (value == null || value.IndexOf(',') < 0 || value.IndexOf(Scheme, StringComparison.OrdinalIgnoreCase) < 0) return null;
        var entries = value.Split(',');
        var any = false;
        for (var i = 0; i < entries.Length; i++)
            if (Map(entries[i].Trim()) is { } m) { entries[i] = (i > 0 ? " " : "") + m; any = true; }
        return any ? string.Join(",", entries) : null;
    }

    static string? Find(string relative)
    {
        if (FindUnder(root, relative) is { } found) return found;
        return packageRoot != null && !string.Equals(packageRoot, root, StringComparison.OrdinalIgnoreCase) ? FindUnder(packageRoot, relative) : null;
    }

    static string? FindUnder(string root, string relative)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path);
        if (dir == null || !Directory.Exists(dir)) return null;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        foreach (var scale in new[] { "100", "125", "150", "200", "400" })
        {
            var qualified = Path.Combine(dir, $"{name}.scale-{scale}{ext}");
            if (File.Exists(qualified)) return qualified;
        }
        return Directory.EnumerateFiles(dir, $"{name}.*{ext}").FirstOrDefault();
    }
}
