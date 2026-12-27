// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The classes that exist twice: Windows.UI.Xaml.Controls.ProgressBar and WinUI 2's Microsoft.UI.Xaml.Controls.ProgressBar are one
// class of Uno's, but two for an application, with interfaces of their own. An object is the WinUI 2 one when the application
// asked for it: an element of a page in WinUI 2's namespace (marked while the page is read), or an object made by its WinUI 2
// name. The objects such a control makes itself (its event arguments, its items) follow the control. Everything else is Windows'.
using System.Collections.Concurrent;
using System.Xml.Linq;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static unsafe class WinUi2
{
    /* The controls that hold items, where both kinds can meet: a page's <muxc:TabView> is the shim's, but the TabViewItem that the application makes by its
     * name is the object of the WinUI 2 package. Such an item looks for its container in the tree and then uses it as the package's own object in
     * memory (GetAncestorOfType<TabView>, get_self<TabView> in the public WinUI 2 source), which ends the application. So to the package's code the
     * shim's container is none of its own, and it goes on as an item without one; the application, which uses interfaces only, sees no difference.
     * The list is that of every class which the source finds above an object in the tree and then takes for its own: TabView (TabViewItem, TabViewListView),
     * NavigationView (NavigationViewItemBase), NavigationViewItem (NavigationViewItemPresenter), MenuBar (MenuBarItem), TreeView and TreeViewList
     * (TreeViewItem). It also looks for ColorPicker, SwipeControl and ItemsRepeater above an object, but uses their interfaces only. */
    static readonly Guid[] containers =
    [
        Iids.Microsoft_UI_Xaml_Controls_ITabView, Iids.Microsoft_UI_Xaml_Controls_INavigationView, Iids.Microsoft_UI_Xaml_Controls_INavigationViewItem,
        Iids.Microsoft_UI_Xaml_Controls_IMenuBar,
        Iids.Microsoft_UI_Xaml_Controls_ITreeView, Iids.Microsoft_UI_Xaml_Controls_ITreeViewList,
    ];
    /* asked at every QueryInterface: the first four bytes tell nearly all of them apart */
    static readonly uint[] starts = [.. containers.Select(static iid => BitConverter.ToUInt32(iid.ToByteArray()))];

    internal static bool IsContainer(Guid* iid)
    {
        var start = *(uint*)iid;
        foreach (var s in starts)
            if (s == start) return Array.IndexOf(containers, *iid) >= 0;
        return false;
    }

    /* whether the code at an address is the WinUI 2 package's (the self-test has another answer) */
    internal static Func<IntPtr, bool> InPackage = IsInPackage;
    static readonly ConcurrentDictionary<IntPtr, bool> packageModules = new();

    /* one of these, asked for from CALLER: true for the package */
    internal static bool Foreign(Guid iid, IntPtr caller)
    {
        if (!InPackage(caller)) return false;
        if (Ccw.Tracing) Ccw.Log($"the WinUI 2 package asks for its own container ({iid}): not the shim's");
        return true;
    }

    static bool IsInPackage(IntPtr address)
    {
        IntPtr module;
        if (GetModuleHandleExW(6 /* FROM_ADDRESS | UNCHANGED_REFCOUNT */, address, &module) == 0) return false;   /* code made at run time */
        return packageModules.GetOrAdd(module, static m =>
        {
            var name = stackalloc char[1024];
            var length = (int)GetModuleFileNameW(m, name, 1024);
            return Path.GetFileName(new string(name, 0, length)).Equals("Microsoft.UI.Xaml.dll", StringComparison.OrdinalIgnoreCase);
        });
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int GetModuleHandleExW(uint flags, IntPtr address, IntPtr* module);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint GetModuleFileNameW(IntPtr module, char* name, uint size);

    const string winui2 = "Microsoft.UI.Xaml.";
    const string shimWinUi2 = "XamlShim.Abi.Microsoft_UI_Xaml_", shimWindows = "XamlShim.Abi.UI_Xaml_";

    /* class name without its namespace's first part ("Controls.ProgressBar") -> both shims, or null when it is no double */
    static readonly ConcurrentDictionary<string, (Type WinUi2, Type Windows)?> doubles = new();
    /* the WinUI 2 controls the application has used, by simple name */
    static readonly ConcurrentDictionary<string, bool> used = new();

    public static Mux.DependencyProperty KindProperty { get; } = Mux.DependencyProperty.RegisterAttached(
        "Kind", typeof(string), typeof(WinUi2), new Mux.PropertyMetadata(null, (_, e) => { if (e.NewValue is string name) Use(name); }));

    public static string? GetKind(Mux.DependencyObject o) => (string?)o.GetValue(KindProperty);

    public static void SetKind(Mux.DependencyObject o, string? value) => o.SetValue(KindProperty, value);

    static (Type WinUi2, Type Windows)? Double(string rest) => doubles.GetOrAdd(rest, r =>
    {
        static Type? Shim(string name) => typeof(WinUi2).Assembly.GetType(name) is { IsAbstract: false } t && typeof(ShimObject).IsAssignableFrom(t) &&
                                          !typeof(ShimFactory).IsAssignableFrom(t) ? t : null;
        var name = r.Replace('.', '_');
        return Shim(shimWinUi2 + name) is { } a && Shim(shimWindows + name) is { } b ? (a, b) : null;
    });

    /* the application uses WinUI 2's control of this simple name */
    static void Use(string simple)
    {
        used.TryAdd(simple, true);
        if (simple is "RefreshContainer" or "RefreshVisualizer") used.TryAdd("Refresh", true);
        if (simple == "ColorPicker") used.TryAdd("Color", true);
        if (simple == "CommandBarFlyout") used.TryAdd("CommandBarFlyoutCommandBar", true);
    }

    /* an object is made by its class name */
    internal static void Made(string className)
    {
        if (className.StartsWith(winui2, StringComparison.Ordinal)) Use(className[(className.LastIndexOf('.') + 1)..]);
    }

    /* the shim class of an object whose class exists twice; null for the others */
    internal static Type? ShimOf(object uno)
    {
        if (uno.GetType().FullName is not { } full || !full.StartsWith(winui2, StringComparison.Ordinal) ||
            Double(full[winui2.Length..]) is not { } both) return null;
        if (uno is Mux.DependencyObject d && GetKind(d) != null) return both.WinUi2;
        /* not the control itself, which would be marked: <ProgressBar> beside <muxc:ProgressBar> is Windows' */
        var simple = uno.GetType().Name;
        foreach (var name in used.Keys)
            if (simple.Length > name.Length && simple.StartsWith(name, StringComparison.Ordinal)) return both.WinUi2;
        return both.Windows;
    }

    /* the elements of a page that name WinUI 2's class of a double: before anything else rewrites them */
    internal static void Mark(XElement root, XNamespace shimNamespace)
    {
        foreach (var e in root.DescendantsAndSelf())
        {
            var ns = e.Name.NamespaceName;
            if (!ns.StartsWith("using:" + winui2, StringComparison.Ordinal) || e.Name.LocalName.Contains('.')) continue;
            if (ns.IndexOf('?') is var cut and > 0) ns = ns[..cut];
            if (Double(ns[("using:" + winui2).Length..] + "." + e.Name.LocalName) is null) continue;
            /* the first attribute: the object must be known before its connection id hands it to the application */
            var attributes = e.Attributes().ToList();
            e.ReplaceAttributes(new XAttribute(shimNamespace + "WinUi2.Kind", e.Name.LocalName), attributes);
        }
    }
}
