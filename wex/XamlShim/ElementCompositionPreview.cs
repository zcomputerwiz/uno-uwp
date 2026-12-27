// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Hosting.ElementCompositionPreview on Uno's composition. A member that is not built yet logs its call (with the
// elements and objects it was given) and fails with E_NOTIMPL. Composition objects of another compositor (Wine's Windows.UI.Composition)
// are named as foreign in the log.

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Hosting_ElementCompositionPreview_Factory
{
    const int E_NOTIMPL = unchecked((int)0x80004001);

    static string Describe(IntPtr p)
    {
        if (p == IntPtr.Zero) return "null";
        var o = Boxing.Unbox(p);
        if (o is null) return $"native {p:x} (not a shim object{ForeignClass(p)})";
        return o is Microsoft.UI.Xaml.FrameworkElement fe ? $"{o.GetType().Name} '{fe.Name}'" : o.GetType().Name;
    }

    /* the runtime class name of a native object (IInspectable::GetRuntimeClassName, slot 4), to tell Wine's composition
     * objects from others */
    static string ForeignClass(IntPtr p)
    {
        IntPtr h;
        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)p)[4])(p, &h) < 0) return "";
        var name = HString.Read(h);
        HString.Delete(h);
        return $", {name}";
    }

    [System.Runtime.InteropServices.DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, Guid* iid, IntPtr* factory);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int GetModuleHandleExW(uint flags, IntPtr address, IntPtr* module);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint GetModuleFileNameW(IntPtr module, char* name, uint size);

    /* once: the shim's composition wrappers are not activatable, Windows.UI.Composition.Compositor still activates
     * the system's (Wine's windows.ui); logged with the module its factory's code is in */
    static readonly bool activationChecked = CheckCompositorActivation();

    static bool CheckCompositorActivation()
    {
        var name = HString.Create("Windows.UI.Composition.Compositor");
        var iid = new Guid("00000035-0000-0000-c000-000000000046");   /* IActivationFactory */
        IntPtr factory;
        int hr = RoGetActivationFactory(name, &iid, &factory);
        HString.Delete(name);
        if (hr < 0) { Ccw.Log($"Windows.UI.Composition.Compositor: activation fails ({hr:x8})"); return true; }
        string module = "?";
        IntPtr m;
        if (GetModuleHandleExW(6 /* FROM_ADDRESS | UNCHANGED_REFCOUNT */, (*(IntPtr**)factory)[0], &m) != 0)
        {
            char* buf = stackalloc char[260];
            module = new string(buf, 0, (int)GetModuleFileNameW(m, buf, 260));
        }
        Ccw.Log($"Windows.UI.Composition.Compositor activates from {module}{(Ccw.Unwrap(factory) != null ? " (the shim: wrong)" : "")}");
        Ccw.ComRelease(factory);
        return true;
    }

    static int Probe(string member, string args)
    {
        Ccw.Log($"ElementCompositionPreview.{member}({args}): not implemented yet (probe)");
        return E_NOTIMPL;
    }

    /* the element's visual in Uno's compositor, as Windows.UI.Composition.IVisual (its Compositor is Uno's too) */
    public int GetElementVisual(IntPtr element, IntPtr* result)
    {
        *result = IntPtr.Zero;
        _ = activationChecked;
        if (Boxing.Unbox(element) is not Microsoft.UI.Xaml.UIElement e)
            return Probe("GetElementVisual", Describe(element) + " (not an element)");
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(e);
        ElementPlaces.Remember(visual, e);
        if (Shim.TryFor(visual) is not { } shim)
            return Probe("GetElementVisual", $"{Describe(element)}: no shim class for {visual.GetType().FullName}");
        var p = Ccw.Get(shim);
        /* only a pointer that answers for IVisual: never one whose vtable is another interface's */
        int hr = Ccw.QueryInterface(p, Iids.UI_Composition_IVisual, out var v);
        Ccw.ComRelease(p);
        if (hr < 0) return Probe("GetElementVisual", $"{Describe(element)}: {shim.GetType().Name} does not answer for IVisual");
        if (Ccw.Calls) Ccw.Log($"ElementCompositionPreview.GetElementVisual({Describe(element)}) = {visual.GetType().Name} as {shim.GetType().Name}");
        *result = v;
        return 0;
    }

    public int GetElementChildVisual(IntPtr element, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(element) is not Microsoft.UI.Xaml.UIElement e) return Probe("GetElementChildVisual", Describe(element) + " (not an element)");
        if (childVisuals.TryGetValue(e, out var visual)) *result = Boxing.BoxAs(visual, Iids.UI_Composition_IVisual);
        return 0;
    }

    /* what the application set: Uno's own getter gives the container it puts the visual in */
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Microsoft.UI.Xaml.UIElement, Microsoft.UI.Composition.Visual> childVisuals = new();

    /* XAMLSHIM_VISUALS=1: with the tree of elements, the visuals that the application put over elements, with all that decides whether they are seen */
    internal static void DumpChildVisuals()
    {
        foreach (var (e, v) in childVisuals)
        {
            var f = e as Microsoft.UI.Xaml.FrameworkElement;
            string where = "", hidden = "";
            try { where = $" at {e.TransformToVisual(null).TransformPoint(default)}"; } catch (Exception x) { where = " " + x.GetType().Name; }
            for (Microsoft.UI.Composition.Visual? p = v; p != null; p = p.Parent)
                if (p.Opacity < 1 || !p.IsVisible) hidden += $" [{p.GetType().Name} {p.Comment} opacity {p.Opacity} {(p.IsVisible ? "" : "not visible")}]";
            Ccw.Log($"visuals over {e.GetType().Name} {f?.Name} {f?.ActualWidth:0}x{f?.ActualHeight:0}{where} loaded {f?.IsLoaded} opacity {e.Opacity} {e.Visibility}, hidden by:{hidden}");
            Dump(v, 1);
        }

        static void Dump(Microsoft.UI.Composition.Visual v, int depth)
        {
            var brush = (v as Microsoft.UI.Composition.SpriteVisual)?.Brush;
            var with = brush switch
            {
                Microsoft.UI.Composition.CompositionColorBrush c => $" colour {c.Color}",
                Microsoft.UI.Composition.CompositionSurfaceBrush s => $" surface {s.Surface?.GetType().Name} {(s.Surface as Microsoft.UI.Xaml.Media.LoadedImageSurface)?.DecodedSize} {s.Stretch}",
                Microsoft.UI.Composition.CompositionLinearGradientBrush g => $" gradient {g.StartPoint}-{g.EndPoint} {g.MappingMode} " + string.Join(" ", g.ColorStops.Select(k => $"{k.Offset}:{k.Color}")),
                null => v is Microsoft.UI.Composition.SpriteVisual ? " no brush" : "",
                _ => " " + brush.GetType().Name,
            };
            Ccw.Log($"visuals {new string(' ', 2 * depth)}{v.GetType().Name} {v.Size} at {v.Offset} opacity {v.Opacity}{(v.IsVisible ? "" : " not visible")}{(v.Clip != null ? " clip " + v.Clip.GetType().Name : "")}{with}");
            if (v is Microsoft.UI.Composition.ContainerVisual { Children: { } children }) foreach (var c in children) Dump(c, depth + 1);
        }
    }

    public int SetElementChildVisual(IntPtr element, IntPtr visual)
    {
        if (Boxing.Unbox(element) is not Microsoft.UI.Xaml.UIElement e) return Probe("SetElementChildVisual", Describe(element) + " (not an element)");
        Microsoft.UI.Composition.Visual? v = null;
        if (visual != IntPtr.Zero)
        {
            /* a visual of another compositor (Wine's) cannot take part */
            v = Shim.UnoOf(visual) as Microsoft.UI.Composition.Visual;
            if (v == null) { Ccw.Log($"SetElementChildVisual({Describe(element)}, {Describe(visual)}): not a visual of this compositor"); return unchecked((int)0x80070057); }
        }
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(e, v);
        RelativeVisuals.Placed(v, Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(e));
        childVisuals.Remove(e);
        if (v != null) childVisuals.Add(e, v);
        if (Ccw.Calls) Ccw.Log($"SetElementChildVisual({Describe(element)}, {v?.GetType().Name ?? "null"})");
        return 0;
    }

    public int GetScrollViewerManipulationPropertySet(IntPtr scrollViewer, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(scrollViewer) is not Microsoft.UI.Xaml.Controls.ScrollViewer viewer) return unchecked((int)0x80070057);
        *result = Boxing.BoxAs(Manipulation(viewer), Iids.UI_Composition_ICompositionPropertySet);
        return 0;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Microsoft.UI.Xaml.Controls.ScrollViewer, Microsoft.UI.Composition.CompositionPropertySet> manipulations = new();

    /* Where the content of a scroll viewer is, for expressions: one value, the vector Translation, 0 at the start and negative after scrolling (the documentation's
     * "Enhance existing ScrollViewer experiences"). One set for a viewer; it follows ViewChanged, so once for each step that Uno scrolls. */
    internal static Microsoft.UI.Composition.CompositionPropertySet Manipulation(Microsoft.UI.Xaml.Controls.ScrollViewer viewer) => manipulations.GetValue(viewer, v =>
    {
        var set = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(v).Compositor.CreatePropertySet();
        void Follow() => set.InsertVector3("Translation", new((float)-v.HorizontalOffset, (float)-v.VerticalOffset, 0));
        Follow();
        v.ViewChanged += (_, _) => Follow();
        return set;
    });

    /* The animations with which an element comes and goes (the toolkit's Implicit.ShowAnimations). They are taken and not played: the element
     * appears and disappears at once. An error here would end what the application does for the element beside them, and an animation that
     * stops halfway would leave it transparent. */
    public int SetImplicitShowAnimation(IntPtr element, IntPtr animation) => NotPlayed("SetImplicitShowAnimation", element, animation);

    public int SetImplicitHideAnimation(IntPtr element, IntPtr animation) => NotPlayed("SetImplicitHideAnimation", element, animation);

    static int notPlayed;

    static int NotPlayed(string member, IntPtr element, IntPtr animation)
    {
        if (Boxing.Unbox(element) is not Microsoft.UI.Xaml.UIElement) return Probe(member, Describe(element) + " (not an element)");
        if (Interlocked.Exchange(ref notPlayed, 1) == 0) Ccw.Log($"{member}({Describe(element)}, {Describe(animation)}): implicit show and hide animations are not played");
        return 0;
    }

    /* "Translation" becomes a property of the element's visual that animations can use */
    public int SetIsTranslationEnabled(IntPtr element, byte value)
    {
        if (Boxing.Unbox(element) is not Microsoft.UI.Xaml.UIElement e) return Probe("SetIsTranslationEnabled", Describe(element) + " (not an element)");
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(e, value != 0);
        return 0;
    }

    public int GetPointerPositionPropertySet(IntPtr targetElement, IntPtr* result)
    { *result = IntPtr.Zero; return Probe("GetPointerPositionPropertySet", Describe(targetElement)); }

    public int SetAppWindowContent(IntPtr appWindow, IntPtr xamlContent)
        => Probe("SetAppWindowContent", $"{Describe(appWindow)}, {Describe(xamlContent)}");

    public int GetAppWindowContent(IntPtr appWindow, IntPtr* result)
    { *result = IntPtr.Zero; return Probe("GetAppWindowContent", Describe(appWindow)); }
}
