// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The application's own controls inside Uno's XAML reader. Uno finds a XAML type by its .NET name (using:CalculatorApp
// and TitleBar is CalculatorApp.TitleBar) in the loaded assemblies. Before a page is read, each element of an
// application namespace gets a stand-in .NET type of that name, derived from the Uno class of the control's nearest
// Windows.UI.Xaml base (from the application's IXamlMetadataProvider). The stand-in's constructor has the application
// create the native control (IXamlType.ActivateInstance); the native constructor composes over its base class, and the
// base class's factory takes the stand-in itself as the Uno object, so the element in Uno's tree is the inner object
// of the application's control. Uno sets members through .NET reflection only, so the stand-in also gets a property
// for each member the package's XAML uses on that type and its Uno base lacks (found by reading every compiled XAML file
// of the package once): it forwards to the application's IXamlMember. A markup extension's stand-in forwards
// ProvideValue to the application's IMarkupExtensionOverrides.
using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace XamlShim.Abi;

/* the elements Uno's reader finds in a collection of the application, on their way to it */
public sealed class NativeItems : List<object?>;

public static unsafe partial class NativeControls
{
    static readonly ModuleBuilder module = AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("XamlShim.NativeControls"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("XamlShim.NativeControls");
    static readonly ConcurrentDictionary<string, Type?> standIns = new();
    static readonly MethodInfo construct = typeof(NativeControls).GetMethod(nameof(Construct))!;
    static readonly MethodInfo getMember = typeof(NativeControls).GetMethod(nameof(GetMember))!;
    static readonly MethodInfo setMember = typeof(NativeControls).GetMethod(nameof(SetMember))!;
    static readonly MethodInfo provideValue = typeof(NativeControls).GetMethod(nameof(ProvideValue))!;
    static readonly MethodInfo findProperty = typeof(NativeControls).GetMethod(nameof(FindProperty))!;
    static readonly MethodInfo setText = typeof(NativeControls).GetMethod(nameof(SetText))!;
    static readonly MethodInfo applyingTemplate = typeof(NativeControls).GetMethod(nameof(ApplyingTemplate))!;
    static readonly MethodInfo applyTemplate = typeof(NativeControls).GetMethod(nameof(ApplyTemplate))!;
    static readonly MethodInfo callLayout = typeof(NativeControls).GetMethod(nameof(CallLayout))!;
    /* the assembly of the stand-ins, for Uno's Frame, which finds a page's type by its assembly-qualified name */
    internal static Assembly StandInAssembly => module.Assembly;

    /* a page type without an application behind it, for the self-test */
    internal static Type TestPage(string name)
    {
        lock (module) return module.DefineType(name, TypeAttributes.Public | TypeAttributes.Class, typeof(Microsoft.UI.Xaml.Controls.Page)).CreateType();
    }

    /* a control type with the overrides of NativeOverrides, without an application behind it, for the self-test */
    internal static Type TestControl(string name, Type unoBase)
    {
        lock (module)
        {
            var builder = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Class, unoBase);
            NativeOverrides.Define(builder, unoBase);
            return builder.CreateType();
        }
    }

    internal static void TestNative(object self, ShimObject application) => natives.AddOrUpdate(self, new NativeRef(Ccw.Get(application)));

    static readonly ConditionalWeakTable<object, object> inApply = new();
    static readonly MethodInfo inControlBase = typeof(NativeControls).GetMethod(nameof(InControlBase))!;
    static readonly MethodInfo callControlOverride = typeof(NativeControls).GetMethod(nameof(CallControlOverride))!;
    static readonly ConditionalWeakTable<object, HashSet<string>> inControl = new();

    /* the input and focus overrides of Windows.UI.Xaml.Controls.Control (IControlOverrides) a stand-in routes to the application */
    static readonly string[] controlOverrides =
    [
        "OnPointerEntered", "OnPointerPressed", "OnPointerMoved", "OnPointerReleased", "OnPointerExited", "OnPointerCaptureLost",
        "OnPointerCanceled", "OnPointerWheelChanged", "OnTapped", "OnDoubleTapped", "OnHolding", "OnRightTapped",
        "OnKeyUp", "OnKeyDown", "OnGotFocus", "OnLostFocus"
    ];

    /* true while the application's override NAME runs for this element: its call to the base is Uno's */
    public static bool InControlBase(object self, string name)
    {
        lock (inControl) return inControl.TryGetValue(self, out var names) && names.Contains(name);
    }

    /* the application's override NAME (IControlOverrides) for a stand-in, given the event arguments; false when the
     * application has none to call (the base is Uno's then). The application decides whether to call its base. */
    public static bool CallControlOverride(object self, string name, object args)
    {
        var native = Native(self);
        if (native == IntPtr.Zero || Ccw.QueryInterface(native, Iids.UI_Xaml_Controls_IControlOverrides, out var overrides) < 0) return false;
        HashSet<string> names;
        lock (inControl) names = inControl.GetValue(self, _ => []);
        lock (names) names.Add(name);
        IntPtr abi = IntPtr.Zero;
        try
        {
            abi = Boxing.Box(args);
            var call = typeof(UI_Xaml_Controls_IControlOverrides_Call).GetMethod(name)!;
            int hr = (int)call.Invoke(null, [overrides, abi])!;
            if (hr < 0) Ccw.Log($"{name} of {self.GetType().FullName}: {hr:x8}");
            return true;
        }
        finally
        {
            lock (names) names.Remove(name);
            if (abi != IntPtr.Zero) Ccw.ComRelease(abi);
            Ccw.ComRelease(overrides);
        }
    }

    /* the layout overrides of the application that run now, innermost last: a call to its base comes back to the stand-in */
    [ThreadStatic] static List<(object Element, bool Arrange)>? inLayout;
    /* the application's classes without overrides of a kind: their objects give our own interface. By class for the stand-ins; a
     * code type serves many classes, so its objects remember it themselves. */
    static readonly ConcurrentDictionary<(Type, Guid), bool> without = new();

    internal static bool HasNone(object self, Guid overrides) =>
        natives.TryGetValue(self, out var n) && n.FromCode ? n.Without?.Contains(overrides) == true : without.ContainsKey((self.GetType(), overrides));

    /* true the first time */
    internal static bool SetNone(object self, Guid overrides) =>
        natives.TryGetValue(self, out var n) && n.FromCode ? (n.Without ??= []).Add(overrides) : without.TryAdd((self.GetType(), overrides), true);

    /* the application's MeasureOverride or ArrangeOverride (a panel that places its children itself); false when it has none,
     * when it failed, or when this is its call to the base: Uno's then */
    public static bool CallLayout(object self, bool arrange, Windows.Foundation.Size size, out Windows.Foundation.Size result)
    {
        result = default;
        if (HasNone(self, Iids.UI_Xaml_IFrameworkElementOverrides)) return false;
        var running = inLayout ??= [];
        for (var i = running.Count - 1; i >= 0; i--)
            if (ReferenceEquals(running[i].Element, self) && running[i].Arrange == arrange) return false;
        var native = Native(self);
        if (native == IntPtr.Zero || Ccw.QueryInterface(native, Iids.UI_Xaml_IFrameworkElementOverrides, out var overrides) < 0) return false;
        if (Ccw.IsOwnBlock(overrides))
        {
            Ccw.ComRelease(overrides);
            SetNone(self, Iids.UI_Xaml_IFrameworkElementOverrides);
            return false;
        }
        running.Add((self, arrange));
        try
        {
            Foundation_Size given = new() { Width = (float)size.Width, Height = (float)size.Height }, answer = default;
            int hr = arrange ? UI_Xaml_IFrameworkElementOverrides_Call.ArrangeOverride(overrides, given, &answer)
                             : UI_Xaml_IFrameworkElementOverrides_Call.MeasureOverride(overrides, given, &answer);
            if (hr < 0)
            {
                Ccw.Log($"{(arrange ? "Arrange" : "Measure")}Override of {self.GetType().FullName}: {hr:x8}");
                return false;
            }
            if (!float.IsFinite(answer.Width) || !float.IsFinite(answer.Height))
                Ccw.Log($"{(arrange ? "Arrange" : "Measure")}Override of {self.GetType().FullName} '{(self as Microsoft.UI.Xaml.FrameworkElement)?.Name}': given {given.Width}x{given.Height}, answers {answer.Width}x{answer.Height}, " +
                        $"desired {(self as Microsoft.UI.Xaml.UIElement)?.DesiredSize}, height {(self as Microsoft.UI.Xaml.FrameworkElement)?.Height}");
            result = new Windows.Foundation.Size(answer.Width, answer.Height);
            return true;
        }
        finally
        {
            running.RemoveAt(running.Count - 1);
            Ccw.ComRelease(overrides);
        }
    }

    /* true while the application's OnApplyTemplate runs for this element (its call to the base is Uno's) */
    public static bool ApplyingTemplate(object self) => inApply.TryGetValue(self, out _);

    /* the application's OnApplyTemplate for a stand-in; false when it has none to call */
    public static bool ApplyTemplate(object self)
    {
        var native = Native(self);
        if (native == IntPtr.Zero || Ccw.QueryInterface(native, Iids.UI_Xaml_IFrameworkElementOverrides, out var overrides) < 0) return false;
        inApply.AddOrUpdate(self, self);
        try
        {
            int hr = UI_Xaml_IFrameworkElementOverrides_Call.OnApplyTemplate(overrides);
            if (hr < 0) Ccw.Log($"OnApplyTemplate of {self.GetType().FullName}: {hr:x8}");
            return true;
        }
        finally
        {
            inApply.Remove(self);
            Ccw.ComRelease(overrides);
        }
    }
    static readonly MethodInfo selectTemplateOf = typeof(NativeControls).GetMethod(nameof(SelectTemplateOf))!;

    /* the application's SelectTemplateCore (IDataTemplateSelectorOverrides) for a selector stand-in; null when it has none or
     * returns none */
    public static unsafe Microsoft.UI.Xaml.DataTemplate? SelectTemplateOf(object self, object? item, object? container)
    {
        var native = Native(self);
        if (native == IntPtr.Zero) return null;
        IntPtr itemPtr = Boxing.BoxObject(item), containerPtr = Boxing.Box(container), result = IntPtr.Zero;
        try
        {
            if (container != null && Ccw.QueryInterface(native, Iids.UI_Xaml_Controls_IDataTemplateSelectorOverrides, out var overrides) >= 0)
            {
                try
                {
                    int hr = UI_Xaml_Controls_IDataTemplateSelectorOverrides_Call.SelectTemplateCore(overrides, itemPtr, containerPtr, &result);
                    if (hr < 0) Ccw.Log($"SelectTemplateCore of {self.GetType().FullName}: {hr:x8}");
                }
                finally { Ccw.ComRelease(overrides); }
            }
            else if (Ccw.QueryInterface(native, Iids.UI_Xaml_Controls_IDataTemplateSelectorOverrides2, out var overrides2) >= 0)
            {
                try
                {
                    int hr = UI_Xaml_Controls_IDataTemplateSelectorOverrides2_Call.SelectTemplateForItemCore(overrides2, itemPtr, &result);
                    if (hr < 0) Ccw.Log($"SelectTemplateForItemCore of {self.GetType().FullName}: {hr:x8}");
                }
                finally { Ccw.ComRelease(overrides2); }
            }
            if (Ccw.Calls) Ccw.Log($"SelectTemplate {self.GetType().Name} item {item?.GetType().Name} -> {result:x}");
            return result == IntPtr.Zero ? null : Boxing.Unbox(result) as Microsoft.UI.Xaml.DataTemplate;
        }
        finally
        {
            if (result != IntPtr.Zero) Ccw.ComRelease(result);
        }
    }

    /* the application's SelectStyleCore (IStyleSelectorOverrides) for a selector stand-in; null when it returns none */
    public static unsafe Microsoft.UI.Xaml.Style? SelectStyleOf(object self, object? item, object? container)
    {
        var native = Native(self);
        if (native == IntPtr.Zero || Ccw.QueryInterface(native, Iids.UI_Xaml_Controls_IStyleSelectorOverrides, out var overrides) < 0) return null;
        IntPtr itemPtr = Boxing.BoxObject(item), containerPtr = Boxing.Box(container), result = IntPtr.Zero;
        try
        {
            int hr = UI_Xaml_Controls_IStyleSelectorOverrides_Call.SelectStyleCore(overrides, itemPtr, containerPtr, &result);
            if (Ccw.Calls || hr < 0) Ccw.Log($"SelectStyleCore of {self.GetType().FullName}: {hr:x8} -> {result:x}");
            return hr < 0 || result == IntPtr.Zero ? null : Boxing.Unbox(result) as Microsoft.UI.Xaml.Style;
        }
        finally
        {
            foreach (var p in new[] { result, itemPtr, containerPtr, overrides }) if (p != IntPtr.Zero) Ccw.ComRelease(p);
        }
    }
    static readonly MethodInfo selectStyleOf = typeof(NativeControls).GetMethod(nameof(SelectStyleOf))!;

    static readonly HashSet<string> initialized = new();

    /* the application's own base classes of one of its types, nearest first (a trigger that derives from the toolkit's): each has members and
     * dependency properties of its own, and its metadata names only those */
    static readonly ConcurrentDictionary<string, string[]> ownBases = new();
    internal static string[] OwnBases(string type)
    {
        if (ownBases.TryGetValue(type, out var known)) return known;
        if (XamlType(type) is var t && t == IntPtr.Zero) return [];
        var found = new List<string>();
        for (var first = true; t != IntPtr.Zero; first = false)
        {
            IntPtr h = IntPtr.Zero, next = IntPtr.Zero;
            UI_Xaml_Markup_IXamlType_Call.get_FullName(t, &h);
            var name = HString.Read(h);
            HString.Delete(h);
            var own = !name.StartsWith("Windows.", StringComparison.Ordinal) && !name.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) && name != "Object";
            if ((own || PackageBase(name) != null) && !first) found.Add(name);
            if (!own || UI_Xaml_Markup_IXamlType_Call.get_BaseType(t, &next) < 0) next = IntPtr.Zero;
            Ccw.ComRelease(t);
            t = next;
        }
        return ownBases[type] = found.ToArray();
    }

    /* the dependency property an application type registered under a name (it or a base), or null; asking the
     * application's metadata for the member first has the type registered its properties */
    public static Microsoft.UI.Xaml.DependencyProperty? FindProperty(string type, string member)
    {
        Microsoft.UI.Xaml.DependencyProperty? Look()
        {
            for (var t = standIns.TryGetValue(type, out var s) ? s : null; t != null; t = t.BaseType)
                if (DependencyProperties.Registered.TryGetValue((t, member), out var dp)) return dp;
            foreach (var b in OwnBases(type))
                if ((b.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) ? NativeTypes.StandIn(b) : StandIn(b)) is { } owner &&
                    DependencyProperties.Registered.TryGetValue((owner, member), out var dp)) return dp;
            return null;
        }
        if (Look() is { } found) return found;
        var m = XamlMember(type, member);
        if (m != IntPtr.Zero) Ccw.ComRelease(m);
        /* an application class registers its properties in its static constructor, which IXamlType.RunInitializer runs
         * (as the XAML framework has it run before it looks a type's properties up) */
        if (Look() == null && initialized.Add(type) && XamlType(type) is var xamlType && xamlType != IntPtr.Zero)
        {
            int hr = UI_Xaml_Markup_IXamlType_Call.RunInitializer(xamlType);
            Ccw.ComRelease(xamlType);
            Ccw.Log($"{type}: RunInitializer {hr:x8}");
        }
        var after = Look();
        if (after == null) Ccw.Log($"{type}.{member}Property: no dependency property registered");
        return after;
    }

    /* the application's object behind each stand-in */
    sealed class NativeRef(IntPtr pointer, bool separate)
    {
        public NativeRef(IntPtr pointer) : this(pointer, false) { }
        public readonly IntPtr Pointer = pointer;
        public readonly bool Separate = separate;   /* its base object is another one than the stand-in */
        public bool FromCode;                       /* made by the application's code, not for markup (CodeType) */
        public HashSet<Guid>? Without;
    }
    static readonly ConditionalWeakTable<object, NativeRef> natives = new();

    /* the members the package's XAML uses on each application type, from all its compiled XAML */
    static Dictionary<string, HashSet<string>>? usedMembers;
    /* of them, those a file gives as an attribute (Items="{StaticResource X}") or as one markup element: never typed as NativeItems */
    static readonly HashSet<string> writtenAsValue = new();

    [GeneratedRegex(@"\{(\w+):(\w+)\s*([^{}]*)\}")]
    private static partial Regex MarkupUse();
    [GeneratedRegex(@"(\w+)\s*=")]
    private static partial Regex MemberAssignment();

    internal static string? ApplicationType(XNamespace ns, string localName)
    {
        var n = ns.NamespaceName;
        if (!n.StartsWith("using:", StringComparison.Ordinal) || localName.Contains('.')) return null;
        var clr = n["using:".Length..];
        /* the framework's are Windows.* and Microsoft.UI.* (the controls library, which is Uno's here). Everything else is the
         * package's own, whatever its name says: Win2D, the Community Toolkit, and the applications of Microsoft
         * (Microsoft.Terminal.UI, Microsoft.Media.Player.Converters) */
        if (clr.StartsWith("Windows.", StringComparison.Ordinal) || clr == "Microsoft.UI" || clr.StartsWith("Microsoft.UI.", StringComparison.Ordinal)) return null;
        return clr + "." + localName;
    }

    static Dictionary<string, HashSet<string>> UsedMembers()
    {
        if (usedMembers != null) return usedMembers;
        var used = new Dictionary<string, HashSet<string>>();
        void Add(string type, string member, bool value = true)
        {
            if (value) writtenAsValue.Add(type + "." + member);
            if (!used.TryGetValue(type, out var set)) used[type] = set = new HashSet<string>();
            set.Add(member);
        }
        int files = 0;
        var dump = Ccw.Calls ? Path.Combine(Path.GetTempPath(), "xamlshim-xaml") : null;
        if (dump != null) Directory.CreateDirectory(dump);
        foreach (var (name, doc) in XbfLoader.AllXbf())
        {
            files++;
            if (dump != null)
                File.WriteAllText(Path.Combine(dump, name.Replace('\\', '_').Trim('_') + ".xaml"), doc.ToString());
            foreach (var e in doc.Root!.DescendantsAndSelf())
            {
                if (ApplicationType(e.Name.Namespace, e.Name.LocalName) is { } type)
                    foreach (var a in e.Attributes())
                        if (!a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None && !a.Name.LocalName.Contains('.'))
                            Add(type, a.Name.LocalName);
                /* attached properties as attributes: <Border my:CardPanel.Part="Content"> */
                foreach (var a in e.Attributes())
                    if (a.Name.Namespace != XNamespace.None && a.Name.LocalName.IndexOf('.') is var at and > 0 && ApplicationType(a.Name.Namespace, a.Name.LocalName[..at]) is { } attaching)
                        Add(attaching, a.Name.LocalName[(at + 1)..]);
                var dot = e.Name.LocalName.IndexOf('.');
                if (dot > 0 && ApplicationType(e.Name.Namespace, e.Name.LocalName[..dot]) is { } owner)
                    Add(owner, e.Name.LocalName[(dot + 1)..],
                        e.Elements().FirstOrDefault()?.Name.LocalName is null or "Binding" or "StaticResource" or "ThemeResource" or "CustomResource" or "Bind");
                /* a style's setters on an application type (TargetType="CalculatorButton" or "local:CalculatorButton") */
                if (e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value is { } setter && !setter.Contains('.') &&
                    !setter.Contains('(') && e.Ancestors().FirstOrDefault(p => p.Name.LocalName == "Style")?.Attribute("TargetType")?.Value is { } target)
                {
                    var colon = target.IndexOf(':');
                    if (colon > 0)
                    {
                        if (e.GetNamespaceOfPrefix(target[..colon]) is { } ns && ApplicationType(ns, target[(colon + 1)..]) is { } styled)
                            Add(styled, setter);
                    }
                    else
                        foreach (var d in e.AncestorsAndSelf().SelectMany(p => p.Attributes()).Where(d => d.IsNamespaceDeclaration))
                            if (ApplicationType(d.Value, target) is { } candidate) Add(candidate, setter);
                }
                foreach (var a in e.Attributes())
                    foreach (Match m in MarkupUse().Matches(a.Value))
                    {
                        var ns = e.GetNamespaceOfPrefix(m.Groups[1].Value);
                        if (ns == null || ApplicationType(ns, m.Groups[2].Value) is not { } extension) continue;
                        foreach (Match assignment in MemberAssignment().Matches(m.Groups[3].Value))
                            Add(extension, assignment.Groups[1].Value);
                    }
            }
        }
        Ccw.Log($"application XAML: {files} files, {used.Count} application types with members");
        return usedMembers = used;
    }

    /* the stand-in under construction, taken by the base class's factory */
    [ThreadStatic] static object? pending;

    /* <x:Double x:Key="Wide">1008</x:Double> ... <my:Breakpoint MinWidth="{StaticResource Wide}"/>, in one dictionary: my:Breakpoint is no DependencyObject,
     * so Uno's reader needs the value at once, and finds none, since the dictionary is still being read. Every breakpoint of the application got null, a
     * width of 0, and the last one always held. The number or text is written in the place of its name; a key with several values (themes) is left. */
    internal static void PlainObjectResources(XElement root, Func<string, bool> plain)
    {
        Dictionary<string, string?>? values = null;
        foreach (var e in root.DescendantsAndSelf())
        {
            if (!e.Attributes().Any(a => a.Value.StartsWith("{StaticResource ", StringComparison.Ordinal)) || ApplicationType(e.Name.Namespace, e.Name.LocalName) is not { } type || !plain(type)) continue;
            if (values == null)
            {
                values = new();
                foreach (var r in root.Descendants().Where(r => r.Name.Namespace == xaml && !r.HasElements && r.Name.LocalName is "Double" or "Single" or "Int32" or "Int64" or "Boolean" or "String"))
                    if (r.Attribute(xaml + "Key")?.Value is { } key) values[key] = values.TryGetValue(key, out var other) && other != r.Value ? null : r.Value;
            }
            foreach (var a in e.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Value.StartsWith("{StaticResource ", StringComparison.Ordinal) && a.Value.EndsWith('}')))
                if (values.TryGetValue(a.Value["{StaticResource ".Length..^1].Trim(), out var value) && value != null && !value.StartsWith('{')) a.Value = value;
        }
    }

    static readonly XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    /* the stand-in types of the application's elements in a XAML document (namespaces using:X outside Windows and
     * Microsoft.UI), defined before Uno reads it */
    public static void Prepare(XElement root)
    {
        AttachedLists.Rewrite(root, IsCollectionMember);
        foreach (var e in root.DescendantsAndSelf())
        {
            if (ApplicationType(e.Name.Namespace, e.Name.LocalName) is { } type) StandIn(type);
            /* the owner of an attached property that is written as an element (<ex:UIElementEx.DropConfiguration><ex:DropConfiguration/>...); a
             * collection is not one any more (AttachedLists) */
            var dot = e.Name.LocalName.IndexOf('.');
            if (dot > 0 && e.Parent != null && e.Parent.Name.LocalName != e.Name.LocalName[..dot] &&
                ApplicationType(e.Name.Namespace, e.Name.LocalName[..dot]) is { } owner && e.Elements().Count() == 1) StandIn(owner);
            /* markup extensions used in attribute values */
            foreach (var a in e.Attributes())
                foreach (Match m in MarkupUse().Matches(a.Value))
                    if (e.GetNamespaceOfPrefix(m.Groups[1].Value) is { } ns && ApplicationType(ns, m.Groups[2].Value) is { } extension)
                        StandIn(extension);
        }
        PlainObjectResources(root, type => typeof(NativeStandInObject).IsAssignableFrom(StandIn(type)));
        /* An application's class registers its attached properties in its static constructor. When the page is the first to use one, nothing has run that yet,
         * and Uno's reader left the attribute out without a word. FindProperty has it run, as the XAML framework does before it looks a type's properties up. */
        foreach (var (owner, member) in AttachedUses(root, ApplicationType))
            if (attachedUsed.Add((owner, member)) && StandIn(owner) != null && IsAttachable(owner, member)) FindProperty(owner, member);
    }

    static readonly HashSet<(string Owner, string Member)> attachedUsed = new();

    /* the attached properties of the application that a page sets as attributes: <Border my:CardPanel.Part="Content"> */
    internal static IEnumerable<(string Owner, string Member)> AttachedUses(XElement root, Func<XNamespace, string, string?> applicationType) =>
        from e in root.DescendantsAndSelf()
        from a in e.Attributes()
        where !a.IsNamespaceDeclaration && a.Name.Namespace != XNamespace.None
        let dot = a.Name.LocalName.IndexOf('.')
        where dot > 0
        let owner = applicationType(a.Name.Namespace, a.Name.LocalName[..dot])
        where owner != null
        select (owner, a.Name.LocalName[(dot + 1)..]);

    /* the stand-in of an application control, or null (not a XAML control of the application, or no application yet:
     * then nothing is remembered) */
    public static Type? StandIn(string fullName)
    {
        if (standIns.TryGetValue(fullName, out var known)) return known;
        if (UI_Xaml_Application.Current == null) return null;
        return standIns.GetOrAdd(fullName, Define);
    }

    /* A class of WinUI 2 that the package brings in a library of its own, under a class of the application: the library's object, not one of Uno's class of
     * that name, is what the application's object is made over, and it is made over a class of Windows (its ItemsRepeater over a Panel). That is the class
     * to stand in for; one object of the library's tells it. Null for all others: for a control, too, whose template comes from the library and which Uno's
     * class draws. */
    static readonly ConcurrentDictionary<string, Type?> packageBases = new();

    internal static Type? PackageBase(string name)
    {
        if (!name.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal)) return null;
        return packageBases.GetOrAdd(name, static name =>
        {
            if (ShimFactory.UnoTypeOf(name) is not { } uno || !typeof(Microsoft.UI.Xaml.FrameworkElement).IsAssignableFrom(uno) ||
                typeof(Microsoft.UI.Xaml.Controls.Control).IsAssignableFrom(uno) || !LibraryOfPackage(name)) return null;
            var type = XamlType(name);
            if (type == IntPtr.Zero) return null;
            var (previous, previousMade, previousSkip) = (pending, made, skip);
            (pending, made, skip) = (null, null, 0);
            try
            {
                IntPtr instance = IntPtr.Zero;
                int hr = UI_Xaml_Markup_IXamlType_Call.ActivateInstance(type, &instance);
                var under = hr >= 0 && instance != IntPtr.Zero ? Shim.UnoOf(instance)?.GetType() : null;
                if (under != null && codeTypes.TryGetValue(under.BaseType!, out var own) && own == under) under = under.BaseType;
                Ccw.Log($"native type {name}: the package's library makes it over {under?.FullName ?? "nothing of ours"} ({hr:x8})");
                if (instance != IntPtr.Zero) Ccw.ComRelease(instance);
                return under == uno ? null : under;
            }
            finally
            {
                (pending, made, skip) = (previous, previousMade, previousSkip);
                Ccw.ComRelease(type);
            }
        });
    }

    /* whether another library than this one serves the class */
    static bool LibraryOfPackage(string name)
    {
        var h = HString.Create(name);
        try
        {
            var iid = Ccw.IID_IActivationFactory;
            if (RoGetActivationFactory(h, in iid, out var factory) < 0 || factory == IntPtr.Zero) return false;
            var other = !Ccw.IsOwnBlock(factory);
            Ccw.ComRelease(factory);
            return other;
        }
        finally { HString.Delete(h); }
    }

    [DllImport("combase.dll")]
    static extern int RoGetActivationFactory(IntPtr name, in Guid iid, out IntPtr factory);

    static Type? Define(string fullName)
    {
        var xamlType = XamlType(fullName);
        if (xamlType == IntPtr.Zero) { Ccw.Log($"native type {fullName}: not in the application's metadata"); return null; }
        string? baseName = null, content = null;
        bool isCollection, hasContent;
        try
        {
            baseName = WindowsBase(xamlType);
            content = ContentMember(xamlType);
            isCollection = content == null && IsCollection(xamlType);
            hasContent = content == null && baseName != null && HasMember(xamlType, "Content");
        }
        finally { Ccw.ComRelease(xamlType); }
        /* not a XAML element (a converter, an object of the resources): a plain object forwarding to the application's */
        var unoBase = baseName == null ? typeof(NativeStandInObject)
                    : baseName == "Microsoft.UI.Xaml.Controls.VirtualizingLayout" ? typeof(VirtualizingLayoutStandIn)
                    : baseName == "Microsoft.UI.Xaml.Controls.NonVirtualizingLayout" ? typeof(NonVirtualizingLayoutStandIn)
                    : baseName == "Windows.UI.Xaml.Media.Imaging.BitmapSource" ? typeof(BitmapSourceStandIn)
                    : PackageBase(baseName) ?? NativeTypes.UnoType(baseName) ?? ShimFactory.UnoTypeOf(baseName);
        /* a control of the application with a Content of its own, over a class that has no content property (Control, the transport
         * controls of a player): its metadata does not name it, but its pages have its content as plain children (the decompiler
         * writes Content so) */
        if (hasContent && unoBase != null && !unoBase.IsDefined(typeof(Microsoft.UI.Xaml.Markup.ContentPropertyAttribute), inherit: true)) content = "Content";
        var baseCtor = unoBase?.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
        if (unoBase == null || unoBase.IsSealed || baseCtor == null || !(baseCtor.IsPublic || baseCtor.IsFamily || baseCtor.IsFamilyOrAssembly))
        {
            Ccw.Log($"native type {fullName}: base {baseName ?? "none"} has no Uno class to stand in for it");
            return null;
        }
        UsedMembers().TryGetValue(fullName, out var used);
        var members = new List<string>(used ?? []);
        /* those written with the name of a base class (<base:EqualTrigger.Value> in a <my:EqualTrigger>) */
        foreach (var b in OwnBases(fullName))
            if (UsedMembers().TryGetValue(b, out var inherited)) members.AddRange(inherited.Where(m => !members.Contains(m)).ToList());
        /* implicit content goes to the application's content property */
        if (content != null && !members.Contains(content)) members.Add(content);
        lock (module)
        {
            var builder = module.DefineType(fullName, TypeAttributes.Public | TypeAttributes.Class, unoBase);
            builder.SetCustomAttribute(new(typeof(System.ComponentModel.TypeConverterAttribute).GetConstructor([typeof(Type)])!, [typeof(NativeValueConverter)]));
            var ctor = builder.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes);
            var il = ctor.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, baseCtor);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, fullName);
            il.Emit(OpCodes.Call, construct);
            il.Emit(OpCodes.Ret);

            if (!typeof(Microsoft.UI.Xaml.UIElement).IsAssignableFrom(unoBase) && !typeof(System.Windows.Input.ICommand).IsAssignableFrom(unoBase)) NativeCommands.Define(builder);
            if (unoBase == typeof(NativeStandInObject)) NativeDrawings.Define(builder);

            /* the application's own members: object-typed properties forwarding to its IXamlMember */
            var forwarded = new List<string>();
            foreach (var member in members ?? [])
            {
                /* a member Uno's class has takes Uno's property, unless that one cannot take a value from XAML: a read-only
                 * value (UIElement.Handle, Uno's native handle) beside the application's own Handle */
                if (unoBase.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.FlattenHierarchy)
                        .FirstOrDefault(p => p.Name == member) is { } unoProperty &&
                    (unoProperty.CanWrite || !unoProperty.PropertyType.IsValueType)) continue;
                /* Uno's reader takes the first of several elements for a property that is no list: a list of the application gets
                 * them all in a NativeItems */
                var isList = !writtenAsValue.Contains(fullName + "." + member) && IsCollectionMember(fullName, member);
                var propertyType = isList ? typeof(NativeItems) : typeof(object);
                var property = builder.DefineProperty(member, PropertyAttributes.None, propertyType, null);
                var get = builder.DefineMethod("get_" + member, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                                               propertyType, Type.EmptyTypes);
                var g = get.GetILGenerator();
                if (isList) g.Emit(OpCodes.Ldnull);
                else
                {
                    g.Emit(OpCodes.Ldarg_0);
                    g.Emit(OpCodes.Ldstr, fullName);
                    g.Emit(OpCodes.Ldstr, member);
                    g.Emit(OpCodes.Call, getMember);
                }
                g.Emit(OpCodes.Ret);
                var set = builder.DefineMethod("set_" + member, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                                               null, [propertyType]);
                var s = set.GetILGenerator();
                s.Emit(OpCodes.Ldarg_0);
                s.Emit(OpCodes.Ldstr, fullName);
                s.Emit(OpCodes.Ldstr, member);
                s.Emit(OpCodes.Ldarg_1);
                s.Emit(OpCodes.Call, setMember);
                s.Emit(OpCodes.Ret);
                property.SetGetMethod(get);
                property.SetSetMethod(set);
                forwarded.Add(member);
            }

            /* the application's dependency properties: Uno's reader finds a property through a static XProperty
             * member (style setters, attributes), these return the property the application registered for this type */
            foreach (var member in members ?? [])
            {
                var name = member + "Property";
                if (unoBase.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy) != null ||
                    unoBase.GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy) != null) continue;
                var property = builder.DefineProperty(name, PropertyAttributes.None, typeof(Microsoft.UI.Xaml.DependencyProperty), null);
                var get = builder.DefineMethod("get_" + name, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName |
                                               MethodAttributes.HideBySig, typeof(Microsoft.UI.Xaml.DependencyProperty), Type.EmptyTypes);
                var g = get.GetILGenerator();
                g.Emit(OpCodes.Ldstr, fullName);
                g.Emit(OpCodes.Ldstr, member);
                g.Emit(OpCodes.Call, findProperty);
                g.Emit(OpCodes.Ret);
                property.SetGetMethod(get);
            }

            /* the attached ones: static Get<Name>(DependencyObject) and Set<Name>(DependencyObject, object) */
            foreach (var member in members)
            {
                if (!IsAttachable(fullName, member)) continue;
                var set = builder.DefineMethod("Set" + member, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                                               null, [typeof(Microsoft.UI.Xaml.DependencyObject), typeof(object)]);
                var s = set.GetILGenerator();
                s.Emit(OpCodes.Ldstr, fullName);
                s.Emit(OpCodes.Ldstr, member);
                s.Emit(OpCodes.Ldarg_0);
                s.Emit(OpCodes.Ldarg_1);
                s.Emit(OpCodes.Call, setAttached);
                s.Emit(OpCodes.Ret);
                var get = builder.DefineMethod("Get" + member, MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
                                               typeof(object), [typeof(Microsoft.UI.Xaml.DependencyObject)]);
                var g = get.GetILGenerator();
                g.Emit(OpCodes.Ldstr, fullName);
                g.Emit(OpCodes.Ldstr, member);
                g.Emit(OpCodes.Ldarg_0);
                g.Emit(OpCodes.Call, getAttached);
                g.Emit(OpCodes.Ret);
                Ccw.Log($"native type {fullName}: attached {member}");
            }

            /* Uno's reader takes the content property from ContentPropertyAttribute on the type or a base */
            var contentAttribute = typeof(Microsoft.UI.Xaml.Markup.ContentPropertyAttribute);
            var nameField = contentAttribute.GetField(nameof(Microsoft.UI.Xaml.Markup.ContentPropertyAttribute.Name))!;
            if (content != null)
                builder.SetCustomAttribute(new CustomAttributeBuilder(contentAttribute.GetConstructor(Type.EmptyTypes)!, [],
                                                                      [nameField], [content]));
            /* a collection class of the application (<ux:BreakpointCollection><ux:Breakpoint/>...), also one over the framework's
             * collection of objects (the toolkit's <animations:AnimationSet>): its elements are its content */
            else if (isCollection && (unoBase == typeof(NativeStandInObject) || unoBase == typeof(Microsoft.UI.Xaml.DependencyObjectCollection)))
            {
                const string items = "WexItems";
                var property = builder.DefineProperty(items, PropertyAttributes.None, typeof(NativeItems), null);
                var get = builder.DefineMethod("get_" + items, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                                               typeof(NativeItems), Type.EmptyTypes);
                var g = get.GetILGenerator();
                g.Emit(OpCodes.Ldnull);
                g.Emit(OpCodes.Ret);
                var set = builder.DefineMethod("set_" + items, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                                               null, [typeof(NativeItems)]);
                var s = set.GetILGenerator();
                s.Emit(OpCodes.Ldarg_0);
                s.Emit(OpCodes.Ldstr, fullName);
                s.Emit(OpCodes.Ldarg_1);
                s.Emit(OpCodes.Call, setItems);
                s.Emit(OpCodes.Ret);
                property.SetGetMethod(get);
                property.SetSetMethod(set);
                builder.SetCustomAttribute(new CustomAttributeBuilder(contentAttribute.GetConstructor(Type.EmptyTypes)!, [],
                                                                      [nameField], [items]));
            }
            /* a value type of the application (an enum written as <local:Kind>Value</local:Kind>): the text is the
             * content, made into the application's value by its CreateFromString */
            else if (unoBase == typeof(NativeStandInObject))
            {
                const string text = "WexText";
                var property = builder.DefineProperty(text, PropertyAttributes.None, typeof(string), null);
                var get = builder.DefineMethod("get_" + text, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                                               typeof(string), Type.EmptyTypes);
                var g = get.GetILGenerator();
                g.Emit(OpCodes.Ldnull);
                g.Emit(OpCodes.Ret);
                var set = builder.DefineMethod("set_" + text, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                                               null, [typeof(string)]);
                var s = set.GetILGenerator();
                s.Emit(OpCodes.Ldarg_0);
                s.Emit(OpCodes.Ldstr, fullName);
                s.Emit(OpCodes.Ldarg_1);
                s.Emit(OpCodes.Call, setText);
                s.Emit(OpCodes.Ret);
                property.SetGetMethod(get);
                property.SetSetMethod(set);
                builder.SetCustomAttribute(new CustomAttributeBuilder(contentAttribute.GetConstructor(Type.EmptyTypes)!, [],
                                                                      [nameField], [text]));
            }

            DefineOverrides(builder, unoBase);
            var type = builder.CreateType();
            Ccw.Log($"native type {fullName}: stand-in over {unoBase.FullName}" +
                    (forwarded.Count > 0 ? $", members {string.Join(" ", forwarded)}" : "") +
                    (content != null ? $", content {content}" : ""));
            return type;
        }
    }

    /* the types under the application's objects that its code makes (new CardPanel()), by the class of Uno they are derived from:
     * without one the application's overrides would never be called, and an abstract class (Panel) could not be made at all */
    static readonly ConcurrentDictionary<Type, Type?> codeTypes = new();

    internal static Type? CodeType(Type unoBase) => codeTypes.GetOrAdd(unoBase, static type =>
    {
        if (type.IsSealed || !(typeof(Microsoft.UI.Xaml.FrameworkElement).IsAssignableFrom(type) ||
                               typeof(Microsoft.UI.Xaml.Controls.DataTemplateSelector).IsAssignableFrom(type) ||
                               typeof(Microsoft.UI.Xaml.Media.XamlCompositionBrushBase).IsAssignableFrom(type) ||
                               typeof(Microsoft.UI.Xaml.Controls.StyleSelector).IsAssignableFrom(type))) return null;
        var baseCtor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
        if (baseCtor == null || !(baseCtor.IsPublic || baseCtor.IsFamily || baseCtor.IsFamilyOrAssembly)) return null;
        lock (module)
        {
            var builder = module.DefineType("XamlShim.FromCode." + type.FullName, TypeAttributes.Public | TypeAttributes.Class, type);
            var il = builder.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes).GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, baseCtor);
            il.Emit(OpCodes.Ret);
            DefineOverrides(builder, type);
            return builder.CreateType();
        }
    });

    /* the application's object OUTER was composed over UNO by its own code: its overrides are asked from now on */
    internal static void ComposedInCode(object uno, IntPtr outer)
    {
        if (codeTypes.TryGetValue(uno.GetType().BaseType!, out var own) && own == uno.GetType())
            natives.AddOrUpdate(uno, new NativeRef(outer) { FromCode = true });
    }

    /* the overrides of a stand-in or code type: the application's first */
    static void DefineOverrides(TypeBuilder builder, Type unoBase)
    {
        /* OnApplyTemplate: the application's override (IFrameworkElementOverrides), which finds its template parts;
         * its call to the base comes back here and runs Uno's */
        var unoApply = unoBase.GetMethod("OnApplyTemplate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                                         Type.EmptyTypes);
        if (unoApply != null && unoApply.IsVirtual && !unoApply.IsFinal && (unoApply.IsFamily || unoApply.IsPublic || unoApply.IsFamilyOrAssembly))
        {
            var attributes = (unoApply.IsPublic ? MethodAttributes.Public : MethodAttributes.Family) | MethodAttributes.Virtual | MethodAttributes.HideBySig;
            var apply = builder.DefineMethod("OnApplyTemplate", attributes, typeof(void), Type.EmptyTypes);
            var a = apply.GetILGenerator();
            var runBase = a.DefineLabel();
            var done = a.DefineLabel();
            a.Emit(OpCodes.Ldarg_0);
            a.Emit(OpCodes.Call, applyingTemplate);
            a.Emit(OpCodes.Brtrue, runBase);          /* the application's base call: Uno's */
            a.Emit(OpCodes.Ldarg_0);
            a.Emit(OpCodes.Call, applyTemplate);
            a.Emit(OpCodes.Brtrue, done);             /* the application's override ran */
            a.MarkLabel(runBase);
            a.Emit(OpCodes.Ldarg_0);
            a.Emit(OpCodes.Call, unoApply);
            a.MarkLabel(done);
            a.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(apply, unoApply);
        }

        /* MeasureOverride and ArrangeOverride: the application's first */
        foreach (var arrange in new[] { false, true })
        {
            var name = arrange ? "ArrangeOverride" : "MeasureOverride";
            Type size = typeof(Windows.Foundation.Size);
            var unoLayout = typeof(Microsoft.UI.Xaml.FrameworkElement).IsAssignableFrom(unoBase)
                ? unoBase.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [size], null) : null;
            if (unoLayout == null || !unoLayout.IsVirtual || unoLayout.IsFinal || !(unoLayout.IsFamily || unoLayout.IsPublic || unoLayout.IsFamilyOrAssembly))
                continue;
            var method = builder.DefineMethod(name, (unoLayout.IsPublic ? MethodAttributes.Public : MethodAttributes.Family) | MethodAttributes.Virtual |
                                                    MethodAttributes.HideBySig, size, [size]);
            var l = method.GetILGenerator();
            var answer = l.DeclareLocal(size);
            var runBase = l.DefineLabel();
            l.Emit(OpCodes.Ldarg_0);
            l.Emit(arrange ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            l.Emit(OpCodes.Ldarg_1);
            l.Emit(OpCodes.Ldloca, answer);
            l.Emit(OpCodes.Call, callLayout);
            l.Emit(OpCodes.Brfalse, runBase);
            l.Emit(OpCodes.Ldloc, answer);
            l.Emit(OpCodes.Ret);
            l.MarkLabel(runBase);
            l.Emit(OpCodes.Ldarg_0);
            l.Emit(OpCodes.Ldarg_1);
            l.Emit(OpCodes.Call, unoLayout);
            l.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(method, unoLayout);
        }

        /* the application's input and focus overrides (a toolkit card that is not clickable does not handle the press, but
         * the base of Uno would) */
        if (typeof(Microsoft.UI.Xaml.Controls.Control).IsAssignableFrom(unoBase))
            foreach (var name in controlOverrides)
            {
                var unoMethod = unoBase.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == name && m.IsVirtual && !m.IsFinal && m.GetParameters().Length == 1 &&
                                         (m.IsFamily || m.IsPublic || m.IsFamilyOrAssembly));
                if (unoMethod == null) continue;
                var argType = unoMethod.GetParameters()[0].ParameterType;
                var attributes = (unoMethod.IsPublic ? MethodAttributes.Public : MethodAttributes.Family) | MethodAttributes.Virtual | MethodAttributes.HideBySig;
                var method = builder.DefineMethod(name, attributes, typeof(void), [argType]);
                var ov = method.GetILGenerator();
                var runBase = ov.DefineLabel();
                var done = ov.DefineLabel();
                ov.Emit(OpCodes.Ldarg_0);
                ov.Emit(OpCodes.Ldstr, name);
                ov.Emit(OpCodes.Call, inControlBase);
                ov.Emit(OpCodes.Brtrue, runBase);
                ov.Emit(OpCodes.Ldarg_0);
                ov.Emit(OpCodes.Ldstr, name);
                ov.Emit(OpCodes.Ldarg_1);
                ov.Emit(OpCodes.Call, callControlOverride);
                ov.Emit(OpCodes.Brtrue, done);
                ov.MarkLabel(runBase);
                ov.Emit(OpCodes.Ldarg_0);
                ov.Emit(OpCodes.Ldarg_1);
                ov.Emit(OpCodes.Call, unoMethod);
                ov.MarkLabel(done);
                ov.Emit(OpCodes.Ret);
                builder.DefineMethodOverride(method, unoMethod);
            }

        /* and those that tell it about a change (OnContentChanged, OnValueChanged) */
        NativeOverrides.Define(builder, unoBase);

        /* a page's OnNavigatedTo, OnNavigatedFrom and OnNavigatingFrom are the application's (Uno's do nothing) */
        if (typeof(Microsoft.UI.Xaml.Controls.Page).IsAssignableFrom(unoBase)) PageNavigation.DefineOverrides(builder, unoBase);

        /* a template selector's choice comes from the application's SelectTemplateCore */
        if (typeof(Microsoft.UI.Xaml.Controls.DataTemplateSelector).IsAssignableFrom(unoBase))
        {
            foreach (var withContainer in new[] { false, true })
            {
                var parameters = withContainer ? new[] { typeof(object), typeof(Microsoft.UI.Xaml.DependencyObject) } : new[] { typeof(object) };
                var unoSelect = unoBase.GetMethod("SelectTemplateCore", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, parameters, null);
                if (unoSelect == null || !unoSelect.IsVirtual || unoSelect.IsFinal) continue;
                var select = builder.DefineMethod("SelectTemplateCore", MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.HideBySig,
                                                  typeof(Microsoft.UI.Xaml.DataTemplate), parameters);
                var q = select.GetILGenerator();
                var useBase = q.DefineLabel();
                q.Emit(OpCodes.Ldarg_0);
                q.Emit(OpCodes.Ldarg_1);
                if (withContainer) q.Emit(OpCodes.Ldarg_2); else q.Emit(OpCodes.Ldnull);
                q.Emit(OpCodes.Call, selectTemplateOf);
                q.Emit(OpCodes.Dup);
                q.Emit(OpCodes.Brfalse, useBase);
                q.Emit(OpCodes.Ret);
                q.MarkLabel(useBase);
                q.Emit(OpCodes.Pop);
                q.Emit(OpCodes.Ldarg_0);
                q.Emit(OpCodes.Ldarg_1);
                if (withContainer) q.Emit(OpCodes.Ldarg_2);
                q.Emit(OpCodes.Call, unoSelect);
                q.Emit(OpCodes.Ret);
                builder.DefineMethodOverride(select, unoSelect);
            }
        }

        /* and a style selector's from its SelectStyleCore */
        if (typeof(Microsoft.UI.Xaml.Controls.StyleSelector).IsAssignableFrom(unoBase) &&
            unoBase.GetMethod("SelectStyleCore", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is { IsVirtual: true, IsFinal: false } unoStyle)
        {
            var select = builder.DefineMethod("SelectStyleCore", MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.HideBySig,
                                              unoStyle.ReturnType, unoStyle.GetParameters().Select(p => p.ParameterType).ToArray());
            var q = select.GetILGenerator();
            q.Emit(OpCodes.Ldarg_0);
            q.Emit(OpCodes.Ldarg_1);
            q.Emit(OpCodes.Ldarg_2);
            q.Emit(OpCodes.Call, selectStyleOf);
            q.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(select, unoStyle);
        }

        /* a markup extension's value comes from the application's ProvideValue */
        if (typeof(Microsoft.UI.Xaml.Markup.MarkupExtension).IsAssignableFrom(unoBase))
        {
            var provide = builder.DefineMethod("ProvideValue", MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.HideBySig,
                                               typeof(object), Type.EmptyTypes);
            var p = provide.GetILGenerator();
            p.Emit(OpCodes.Ldarg_0);
            p.Emit(OpCodes.Call, provideValue);
            p.Emit(OpCodes.Ret);
        }
    }

    /* the attached properties of an application type: Uno's reader takes a member as attached when its type has a static
     * Set<Name> (or a static property <Name>); these are the type's, for the members its XAML metadata says are attachable */
    public static void SetAttached(string type, string member, object target, object? value)
    {
        if (FindProperty(type, member) is not { } dp || target is not Microsoft.UI.Xaml.DependencyObject d)
        { Ccw.Log($"set attached {type}.{member}: no dependency property or target"); return; }
        if (Ccw.Calls) Ccw.Log($"set attached {type}.{member} on {d.GetType().Name} {(d as Microsoft.UI.Xaml.FrameworkElement)?.Name} = {NativeObjects.ForLog(value)} ({value?.GetType().Name})");
        d.SetValue(dp, value);
    }

    public static object? GetAttached(string type, string member, object target) =>
        FindProperty(type, member) is { } dp && target is Microsoft.UI.Xaml.DependencyObject d ? d.GetValue(dp) : null;

    static bool IsAttachable(string type, string member)
    {
        var m = XamlMember(type, member);
        if (m == IntPtr.Zero) return false;
        try
        {
            byte attachable;
            return UI_Xaml_Markup_IXamlMember_Call.get_IsAttachable(m, &attachable) >= 0 && attachable != 0;
        }
        finally { Ccw.ComRelease(m); }
    }

    static readonly MethodInfo setAttached = typeof(NativeControls).GetMethod(nameof(SetAttached))!;
    static readonly MethodInfo getAttached = typeof(NativeControls).GetMethod(nameof(GetAttached))!;

    internal static IntPtr Native(object self) => natives.TryGetValue(self, out var n) ? n.Pointer : IntPtr.Zero;

    /* An application's object loads its page in its constructor, so before Construct() has it back: what the page sets on its root
     * (<my:Card AspectRatio="0.53">) needs the object already then. */
    internal static void WhileLoading(object self, IntPtr native, Action action)
    {
        var known = native == IntPtr.Zero || !self.GetType().Assembly.IsDynamic || natives.TryGetValue(self, out _);
        if (!known) natives.Add(self, new NativeRef(native));
        try { action(); }
        finally { if (!known) natives.Remove(self); }
    }

    /* the application's object behind a stand-in (not AddRef'd), or zero */
    public static IntPtr NativeOf(object self) => Native(self);

    /* the application's object where it is not over its stand-in, so that the application must get it and not a wrapper of the
     * stand-in: a plain object, a layout whose base class comes from the package's own WinUI 2 library, and an object whose class made
     * another framework object before its own base object. Not AddRef'd. An element stays what is in the tree. */
    internal static IntPtr SeparateNative(object? value) =>
        value is NativeStandInObject ? Native(value) :
        value is Microsoft.UI.Xaml.DependencyObject and not Microsoft.UI.Xaml.UIElement && natives.TryGetValue(value, out var n) && n.Separate ? n.Pointer : IntPtr.Zero;

    /* diagnostics: what an application's IXamlType says about itself */
    static string Describe(IntPtr xamlType)
    {
        byte constructible = 0, collection = 0, bindable = 0;
        IntPtr h = IntPtr.Zero, parent = IntPtr.Zero;
        int hr = UI_Xaml_Markup_IXamlType_Call.get_IsConstructible(xamlType, &constructible);
        UI_Xaml_Markup_IXamlType_Call.get_IsCollection(xamlType, &collection);
        UI_Xaml_Markup_IXamlType_Call.get_IsBindable(xamlType, &bindable);
        if (UI_Xaml_Markup_IXamlType_Call.get_BaseType(xamlType, &parent) >= 0 && parent != IntPtr.Zero)
        {
            UI_Xaml_Markup_IXamlType_Call.get_FullName(parent, &h);
            Ccw.ComRelease(parent);
        }
        var name = h == IntPtr.Zero ? "none" : HString.Read(h);
        if (h != IntPtr.Zero) HString.Delete(h);
        return $"constructible {constructible} ({hr:x8}) collection {collection} bindable {bindable} base {name}";
    }

    /* the IXamlMember of an application type's member (AddRef'd), or zero */
    internal static IntPtr XamlMember(string type, string member)
    {
        var xamlType = XamlType(type);
        if (xamlType == IntPtr.Zero) return IntPtr.Zero;
        var h = HString.Create(member);
        IntPtr result = IntPtr.Zero;
        int hr = UI_Xaml_Markup_IXamlType_Call.GetMember(xamlType, h, &result);
        /* a type's metadata has its own members; those it inherits are its base's */
        if (hr >= 0 && result == IntPtr.Zero)
            foreach (var b in OwnBases(type))
            {
                var baseType = XamlType(b);
                if (baseType == IntPtr.Zero) continue;
                hr = UI_Xaml_Markup_IXamlType_Call.GetMember(baseType, h, &result);
                Ccw.ComRelease(baseType);
                if (hr < 0 || result != IntPtr.Zero) break;
            }
        HString.Delete(h);
        if (hr < 0 || result == IntPtr.Zero) Ccw.Log($"{type}.{member}: no member ({hr:x8})" + (Ccw.Calls ? " " + Describe(xamlType) : ""));
        Ccw.ComRelease(xamlType);
        return hr < 0 ? IntPtr.Zero : result;
    }

    public static object? GetMember(object self, string type, string member)
    {
        var native = Native(self);
        var m = XamlMember(type, member);
        if (native == IntPtr.Zero || m == IntPtr.Zero) return null;
        try
        {
            IntPtr value;
            Marshal.ThrowExceptionForHR(UI_Xaml_Markup_IXamlMember_Call.GetValue(m, native, &value));
            return Boxing.Unbox(value);
        }
        catch (Exception e) { Ccw.Log($"get {type}.{member}: {e.Message}"); return null; }
        finally { Ccw.ComRelease(m); }
    }

    /* diagnostics: the members XAMLSHIM_PROBE_MEMBERS names (comma-separated) of an application object, read through the
     * application's XAML metadata (its runtime class name as the XAML type) */
    static readonly string[] probeMembers = (Environment.GetEnvironmentVariable("XAMLSHIM_PROBE_MEMBERS") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static void Probe(IntPtr native, string what)
    {
        if (probeMembers.Length == 0 || native == IntPtr.Zero) return;
        IntPtr h;
        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)native)[4])(native, &h) < 0) return;
        var type = HString.Read(h);
        HString.Delete(h);
        /* .NET Native names its own objects by an interface: XAMLSHIM_PROBE_TYPE gives the XAML type instead */
        type = Environment.GetEnvironmentVariable("XAMLSHIM_PROBE_TYPE") is { Length: > 0 } given ? given : type;
        var xamlType = XamlType(type);
        Ccw.Log($"probe {what}: {type}, {(xamlType == IntPtr.Zero ? "not a XAML type of the application" : "a XAML type")}");
        if (xamlType == IntPtr.Zero) return;
        Ccw.ComRelease(xamlType);
        foreach (var member in probeMembers)
        {
            var m = XamlMember(type, member);
            if (m == IntPtr.Zero) continue;
            IntPtr value = IntPtr.Zero;
            int hr = UI_Xaml_Markup_IXamlMember_Call.GetValue(m, native, &value);
            string text = "null";
            if (value != IntPtr.Zero)
            {
                var unboxed = Boxing.Unbox(value);
                text = unboxed is NativeObject no && ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)no.Pointer)[4])(no.Pointer, &h) >= 0
                    ? $"native {HString.Read(h)}" : $"{unboxed}";
                Ccw.ComRelease(value);
            }
            Ccw.Log($"probe {what} {type}.{member}: {hr:x8} {text}");
            Ccw.ComRelease(m);
        }
    }

    public static void SetMember(object self, string type, string member, object? value)
    {
        var native = Native(self);
        var m = XamlMember(type, member);
        if (native == IntPtr.Zero || m == IntPtr.Zero) { Ccw.Log($"set {type}.{member}: no native object or member"); return; }
        if (value is NativeItems items)
        {
            try { SetItems(m, native, items, $"{type}.{member}"); }
            catch (Exception e) { Ccw.Log($"set {type}.{member} (items): {e.Message}"); }
            finally { Ccw.ComRelease(m); }
            return;
        }
        IntPtr boxed = IntPtr.Zero;
        try
        {
            boxed = value is string text ? FromString(m, text) : Boxing.Box(value);
            int hr = UI_Xaml_Markup_IXamlMember_Call.SetValue(m, native, boxed);
            /* an item written in the property element of a collection (<SettingsExpander.Items><SettingsCard/>): it is added to the
             * collection the property holds, which SetValue (the collection itself) refuses */
            if (hr < 0 && value is not string && AddToCollection(m, native, boxed)) hr = 0;
            if (Ccw.Calls || hr < 0) Ccw.Log($"set {type}.{member} = {NativeObjects.ForLog(value)} ({value?.GetType().Name ?? "null"}): {hr:x8}");
        }
        catch (Exception e) { Ccw.Log($"set {type}.{member} = {NativeObjects.ForLog(value)}: {e.Message}"); }
        finally
        {
            if (boxed != IntPtr.Zero) Ccw.ComRelease(boxed);
            Ccw.ComRelease(m);
        }
    }

    static bool IsCollection(IntPtr xamlType)
    {
        byte isCollection = 0;
        return UI_Xaml_Markup_IXamlType_Call.get_IsCollection(xamlType, &isCollection) >= 0 && isCollection != 0;
    }

    /* does a member of an application type hold a collection? The metadata of the application answers for its own types; of the
     * framework's it has the name only. */
    internal static bool IsCollectionMember(string type, string member)
    {
        IntPtr m = XamlMember(type, member), memberType = IntPtr.Zero, h;
        if (m == IntPtr.Zero) return false;
        try
        {
            if (UI_Xaml_Markup_IXamlMember_Call.get_Type(m, &memberType) < 0 || memberType == IntPtr.Zero) return false;
            if (IsCollection(memberType)) return true;
            if (UI_Xaml_Markup_IXamlType_Call.get_FullName(memberType, &h) < 0) return false;
            var name = HString.Read(h);
            HString.Delete(h);
            return name.StartsWith("Windows.UI.Xaml.", StringComparison.Ordinal) && name.EndsWith("Collection", StringComparison.Ordinal);
        }
        finally
        {
            if (memberType != IntPtr.Zero) Ccw.ComRelease(memberType);
            Ccw.ComRelease(m);
        }
    }

    /* the items of an attached list of the application (AttachedLists) */
    internal static void AddToAttached(object element, string owner, string member, List<object> items)
    {
        IntPtr m = XamlMember(owner, member), native = IntPtr.Zero;
        if (m == IntPtr.Zero) { Ccw.Log($"attached {owner}.{member}: no member"); return; }
        try
        {
            native = Boxing.Box(element);
            var all = new NativeItems();
            all.AddRange(items);
            SetItems(m, native, all, $"attached {owner}.{member} of {element.GetType().Name}");
        }
        catch (Exception e) { Ccw.Log($"attached {owner}.{member}: {e.Message}"); }
        finally
        {
            if (native != IntPtr.Zero) Ccw.ComRelease(native);
            Ccw.ComRelease(m);
        }
    }

    /* the elements of a collection member: the one that is the collection itself, or its items */
    static void SetItems(IntPtr member, IntPtr instance, NativeItems items, string what)
    {
        int added = 0;
        foreach (var item in items)
        {
            var boxed = Boxing.Box(item);
            try
            {
                if (items.Count == 1 && UI_Xaml_Markup_IXamlMember_Call.SetValue(member, instance, boxed) >= 0) { added = 1; break; }
                if (AddToCollection(member, instance, boxed)) added++;
            }
            finally { if (boxed != IntPtr.Zero) Ccw.ComRelease(boxed); }
        }
        if (Ccw.Calls || added != items.Count) Ccw.Log($"set {what}: {added} of {items.Count} items");
    }

    /* the elements of a stand-in of an application's collection class */
    public static void SetCollectionItems(object self, string type, NativeItems items)
    {
        var native = Native(self);
        var xamlType = XamlType(type);
        if (native == IntPtr.Zero || xamlType == IntPtr.Zero) { Ccw.Log($"items of {type}: no native object or type"); return; }
        try
        {
            foreach (var item in items)
            {
                var boxed = Boxing.Box(item);
                int hr = UI_Xaml_Markup_IXamlType_Call.AddToVector(xamlType, native, boxed);
                if (hr < 0) Ccw.Log($"items of {type}: AddToVector {item?.GetType().Name}: {hr:x8}");
                if (boxed != IntPtr.Zero) Ccw.ComRelease(boxed);
            }
            if (Ccw.Calls) Ccw.Log($"items of {type} {native:x}: {items.Count} added, it has {SizeOf(native)}");
        }
        catch (Exception e) { Ccw.Log($"items of {type}: {e.Message}"); }
        finally { Ccw.ComRelease(xamlType); }
    }

    /* for the log: how many items a list of the application has, by its IBindableVector; -1 without one */
    internal static int SizeOf(IntPtr list)
    {
        if (list == IntPtr.Zero || Ccw.QueryInterface(list, new Guid("393de7de-6fd0-4c0d-bb71-47244a113e93"), out var vector) < 0) return -1;
        uint size;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)vector)[7])(vector, &size);
        Ccw.ComRelease(vector);
        return hr < 0 ? -1 : (int)size;
    }

    static readonly MethodInfo setItems = typeof(NativeControls).GetMethod(nameof(SetCollectionItems))!;

    static bool AddToCollection(IntPtr member, IntPtr instance, IntPtr item)
    {
        IntPtr type = IntPtr.Zero, collection = IntPtr.Zero;
        try
        {
            if (UI_Xaml_Markup_IXamlMember_Call.get_Type(member, &type) < 0 || type == IntPtr.Zero) return false;
            if (UI_Xaml_Markup_IXamlMember_Call.GetValue(member, instance, &collection) < 0) return false;
            if (!IsCollection(type))
            {
                /* a collection of the framework: Uno's behind it, or a new one for a member that has none yet */
                if (collection == IntPtr.Zero)
                {
                    IntPtr h;
                    if (UI_Xaml_Markup_IXamlType_Call.get_FullName(type, &h) < 0) return false;
                    var name = HString.Read(h);
                    HString.Delete(h);
                    if (!name.EndsWith("Collection", StringComparison.Ordinal) || NativeTypes.UnoType(name) is not { IsAbstract: false } unoType) return false;
                    collection = Boxing.Box(Activator.CreateInstance(unoType));
                    if (UI_Xaml_Markup_IXamlMember_Call.SetValue(member, instance, collection) < 0) return false;
                }
                if (Boxing.Unbox(collection) is not { } list || Boxing.Unbox(item) is not { } value) return false;
                var add = list.GetType().GetMethods().FirstOrDefault(a => a.Name == "Add" && a.GetParameters() is [{ } p] && p.ParameterType.IsInstanceOfType(value));
                add ??= list.GetType().GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICollection<>) &&
                                                                  i.GetGenericArguments()[0].IsInstanceOfType(value)).Select(i => i.GetMethod("Add")).FirstOrDefault();
                add?.Invoke(list, [value]);
                return add != null;
            }
            if (collection == IntPtr.Zero &&
                (UI_Xaml_Markup_IXamlType_Call.ActivateInstance(type, &collection) < 0 || collection == IntPtr.Zero ||
                 UI_Xaml_Markup_IXamlMember_Call.SetValue(member, instance, collection) < 0)) return false;
            int hr = UI_Xaml_Markup_IXamlType_Call.AddToVector(type, collection, item);
            if (hr < 0) Ccw.Log($"AddToVector: {hr:x8}");
            return hr >= 0;
        }
        finally
        {
            if (collection != IntPtr.Zero) Ccw.ComRelease(collection);
            if (type != IntPtr.Zero) Ccw.ComRelease(type);
        }
    }

    [GeneratedRegex(@"^(?:System\.Nullable`1|Windows\.Foundation\.IReference`1)[<\[]+([A-Za-z0-9_.]+)")]
    private static partial Regex NullableName();

    /* XAML text as a value of a type that is not the application's own, by the name its metadata has for it: a string, a number, a
     * structure or an enumeration of the framework (Windows.UI.Xaml.Visibility), a brush, a picture, a font family or a geometry; of a nullable
     * type its value. Null for the
     * application's types, which their own CreateFromString makes. The application's metadata refuses all of these: on Windows the
     * framework converts them. */
    internal static object? TextValue(string name, string text)
    {
        if (NullableName().Match(name) is { Success: true } nullable) name = nullable.Groups[1].Value;
        if (name.StartsWith("System.", StringComparison.Ordinal) && name.IndexOf('.', 7) < 0) name = name[7..];
        var c = System.Globalization.CultureInfo.InvariantCulture;
        switch (name)
        {
        case "String": case "Object": return text;
        case "Boolean": return bool.Parse(text);
        case "Double": return double.Parse(text, c);
        case "Single": case "Float": return float.Parse(text, c);
        case "Int32": return int.Parse(text, c);
        case "UInt32": return uint.Parse(text, c);
        case "Int64": return long.Parse(text, c);
        case "UInt64": return ulong.Parse(text, c);
        case "Int16": return short.Parse(text, c);
        case "UInt16": return ushort.Parse(text, c);
        case "Byte": case "UInt8": return byte.Parse(text, c);
        case "TimeSpan": case "Windows.Foundation.TimeSpan": return TimeSpan.Parse(text, c);
        /* one without a scheme names a file of the package */
        case "Uri": case "Windows.Foundation.Uri":
            return text.Contains(':') && Uri.TryCreate(text, UriKind.Absolute, out var absolute) ? absolute : new Uri("ms-appx:///" + text.TrimStart('/'));
        }
        if (name is "Windows.UI.Xaml.Media.Brush" or "Windows.UI.Xaml.Media.FontFamily" or "Windows.UI.Xaml.Media.Geometry" or "Windows.UI.Xaml.Media.ImageSource")
            return Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(NativeTypes.UnoType(name)!, text);
        if (NativeTypes.UnoType(name) is not { IsValueType: true } type) return null;
        return type.IsEnum ? Enum.Parse(type, text, ignoreCase: true) : Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(type, text);
    }

    /* XAML text as the member's type: the framework's types here, the application's through the type's CreateFromString */
    static IntPtr FromString(IntPtr member, string text)
    {
        IntPtr type, h;
        Marshal.ThrowExceptionForHR(UI_Xaml_Markup_IXamlMember_Call.get_Type(member, &type));
        try
        {
            UI_Xaml_Markup_IXamlType_Call.get_FullName(type, &h);
            var name = HString.Read(h);
            HString.Delete(h);
            if (TextValue(name, text) is { } known) return Boxing.Box(known);
            var s = HString.Create(text);
            IntPtr result;
            int hr = UI_Xaml_Markup_IXamlType_Call.CreateFromString(type, s, &result);
            HString.Delete(s);
            if (hr < 0) Ccw.Log($"\"{text}\" as {name}: {hr:x8}");
            Marshal.ThrowExceptionForHR(hr);
            return result;
        }
        finally { Ccw.ComRelease(type); }
    }

    /* a text as a value of an application's type, or null when its metadata cannot read it */
    internal static object? FromText(string type, string text)
    {
        var xamlType = XamlType(type);
        if (xamlType == IntPtr.Zero) return null;
        var h = HString.Create(text);
        IntPtr value = IntPtr.Zero;
        int hr = UI_Xaml_Markup_IXamlType_Call.CreateFromString(xamlType, h, &value);
        HString.Delete(h);
        Ccw.ComRelease(xamlType);
        if (hr < 0 || value == IntPtr.Zero) return null;
        var read = Boxing.UnboxObject(value);
        Ccw.ComRelease(value);
        return read;
    }

    /* a value stand-in's text: the application's value of its type from that text becomes the native object */
    public static void SetText(object self, string type, string text)
    {
        var xamlType = XamlType(type);
        if (xamlType == IntPtr.Zero) return;
        var h = HString.Create(text);
        IntPtr value = IntPtr.Zero;
        int hr = UI_Xaml_Markup_IXamlType_Call.CreateFromString(xamlType, h, &value);
        HString.Delete(h);
        Ccw.ComRelease(xamlType);
        if (Ccw.Calls || hr < 0) Ccw.Log($"{type} from \"{text}\": {hr:x8}");
        if (hr < 0 || value == IntPtr.Zero) return;
        lock (Shim.Kept) Shim.Kept.Add(value);
        natives.AddOrUpdate(self, new NativeRef(value));
    }

    static bool HasMember(IntPtr xamlType, string name)
    {
        IntPtr member = IntPtr.Zero;
        var h = HString.Create(name);
        int hr = UI_Xaml_Markup_IXamlType_Call.GetMember(xamlType, h, &member);
        HString.Delete(h);
        if (hr < 0 || member == IntPtr.Zero) return false;
        Ccw.ComRelease(member);
        return true;
    }

    /* the name of a XAML type's content property, or null */
    static string? ContentMember(IntPtr xamlType)
    {
        IntPtr member = IntPtr.Zero, h;
        if (UI_Xaml_Markup_IXamlType_Call.get_ContentProperty(xamlType, &member) < 0 || member == IntPtr.Zero) return null;
        try
        {
            if (UI_Xaml_Markup_IXamlMember_Call.get_Name(member, &h) < 0) return null;
            var name = HString.Read(h);
            HString.Delete(h);
            return string.IsNullOrEmpty(name) ? null : name;
        }
        finally { Ccw.ComRelease(member); }
    }

    /* a markup extension stand-in's value: the application's IMarkupExtensionOverrides.ProvideValue */
    public static object? ProvideValue(object self)
    {
        var native = Native(self);
        if (native == IntPtr.Zero || Ccw.QueryInterface(native, Iids.UI_Xaml_Markup_IMarkupExtensionOverrides, out var overrides) < 0)
        {
            Ccw.Log("ProvideValue: no application markup extension");
            return null;
        }
        try
        {
            IntPtr value;
            Marshal.ThrowExceptionForHR(UI_Xaml_Markup_IMarkupExtensionOverrides_Call.ProvideValue(overrides, &value));
            return Boxing.Unbox(value);
        }
        catch (Exception e) { Ccw.Log($"ProvideValue: {e.Message}"); return null; }
        finally { Ccw.ComRelease(overrides); }
    }

    /* called by a stand-in's constructor: the application creates its control over this object */
    public static void Construct(object self, string fullName)
    {
        var xamlType = XamlType(fullName);
        if (xamlType != IntPtr.Zero) Construct(self, fullName, xamlType);
    }

    /* takes the reference on xamlType */
    internal static void Construct(object self, string fullName, IntPtr xamlType)
    {
        /* a value written as an element (an enumeration): its text makes it (SetText), it cannot be made without */
        byte constructible;
        if (UI_Xaml_Markup_IXamlType_Call.get_IsConstructible(xamlType, &constructible) >= 0 && constructible == 0)
        {
            Ccw.ComRelease(xamlType);
            return;
        }
        IntPtr instance;
        int hr;
        /* An application's class may make objects of the same base class before its own base object: a field with an initializer. Then
         * its base object is not the first one made while the stand-in waits but, in every object of the class, the one at the same
         * place. The first time that is seen the object is made once more. Not an element, which may be in use already, nor a
         * layout, whose base class is the package's. */
        var fixable = self is Microsoft.UI.Xaml.DependencyObject and not (Microsoft.UI.Xaml.UIElement or VirtualizingLayoutStandIn or NonVirtualizingLayoutStandIn);
        for (var again = false; ; again = true)
        {
            var (previous, previousMade, previousSkip) = (pending, made, skip);
            var mine = made = [];
            pending = self;
            skip = fixable ? places.GetValueOrDefault(fullName) : 0;
            try { hr = UI_Xaml_Markup_IXamlType_Call.ActivateInstance(xamlType, &instance); }
            finally { (pending, made, skip) = (previous, previousMade, previousSkip); }
            if (hr < 0 || again || !fixable || Shim.UnoOf(instance) is not { } own || own == self || mine.IndexOf(own) is var place && place < 0) break;
            Ccw.Log($"native {fullName}: its base object is number {place} that it makes");
            places[fullName] = place;
            if (Ccw.Wrapped(self) is { } wrong) Ccw.Detach(wrong);
            Ccw.ComRelease(instance);
        }
        Ccw.ComRelease(xamlType);
        if (hr < 0)
        {
            Ccw.Log($"ActivateInstance {fullName}: {hr:x8}");
            PageNavigation.Failed(self, hr);
            /* the native constructor composed over the stand-in, then threw: its object is destroyed */
            if (Ccw.Wrapped(self) is { } composed) Ccw.Detach(composed);
            return;
        }
        lock (Shim.Kept) Shim.Kept.Add(instance);
        natives.AddOrUpdate(self, new NativeRef(instance, self is not NativeStandInObject && Shim.UnoOf(instance) != self));
        if (self is not NativeStandInObject && Shim.UnoOf(instance) != self)
            Ccw.Log($"native {fullName}: the application's control is not over its stand-in");
    }

    /* the objects that were made of the waiting stand-in's base class (the stand-in among them), how many go before it, and the
     * classes where that is not none */
    static List<object>? made;
    static int skip;
    static readonly Dictionary<string, int> places = new();

    /* a framework object that was made because no stand-in took its place */
    public static void Made(object uno) => made?.Add(uno);

    /* the stand-in waiting for its base class's factory, when it is one of that class */
    public static object? TakePending(Type unoType)
    {
        /* exactly its class: a page is a UserControl too, and a control that the page's constructor makes before it calls its own
         * base (a field's initializer) must not get the page's stand-in */
        var standInBase = pending?.GetType().BaseType;
        if (standInBase == typeof(VirtualizingLayoutStandIn) || standInBase == typeof(NonVirtualizingLayoutStandIn) || standInBase == typeof(BitmapSourceStandIn)) standInBase = standInBase.BaseType;
        if (pending == null || standInBase != unoType) return null;
        if (skip > 0) { skip--; return null; }
        var p = pending;
        made?.Add(p);
        pending = null;
        return p;
    }

    /* the application's IXamlType of a type (AddRef'd), or zero */
    static bool answersByName;      /* the application has answered by full name: a name it does not know then is no type of its */
    static IntPtr XamlType(string fullName)
    {
        var app = UI_Xaml_Application.Current;
        if (app == null) return IntPtr.Zero;
        var provider = Ccw.Get(app, Iids.UI_Xaml_Markup_IXamlMetadataProvider);
        if (provider == IntPtr.Zero) return IntPtr.Zero;
        /* by full name (.NET Native providers key GetXamlType by assembly-qualified name), then as a TypeName */
        var h = HString.Create(fullName);
        IntPtr result = IntPtr.Zero;
        int hr = UI_Xaml_Markup_IXamlMetadataProvider_Call.GetXamlTypeByFullName(provider, h, &result);
        if (hr >= 0 && result != IntPtr.Zero) answersByName = true;
        else if (!answersByName)
        {
            var name = new TypeName { Name = h, Kind = 2 };
            result = IntPtr.Zero;
            hr = UI_Xaml_Markup_IXamlMetadataProvider_Call.GetXamlType(provider, name, &result);
        }
        HString.Delete(h);
        Ccw.ComRelease(provider);
        return hr < 0 ? IntPtr.Zero : result;
    }

    /* the full name of the nearest framework base of a XAML type, or null: Windows.UI.Xaml's, or a class of WinUI 2 the shim
     * serves (VirtualizingLayout, NavigationView) */
    internal static string? WindowsBase(IntPtr xamlType)
    {
        Ccw.ComAddRef(xamlType);
        for (var t = xamlType; t != IntPtr.Zero;)
        {
            IntPtr h, next = IntPtr.Zero;
            UI_Xaml_Markup_IXamlType_Call.get_FullName(t, &h);
            var name = HString.Read(h);
            HString.Delete(h);
            if (name.StartsWith("Windows.UI.Xaml.", StringComparison.Ordinal) ||
                name.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) && t != xamlType && ShimFactory.UnoTypeOf(name) is { IsSealed: false } &&
                ClassTable.Interfaces(name) != null)
            {
                Ccw.ComRelease(t);
                return name;
            }
            /* the root has no base type; its metadata answers the question with an exception */
            if (name is "Object" or "System.Object" || UI_Xaml_Markup_IXamlType_Call.get_BaseType(t, &next) < 0) next = IntPtr.Zero;
            Ccw.ComRelease(t);
            t = next;
        }
        return null;
    }
}
