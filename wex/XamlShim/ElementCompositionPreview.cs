// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Hosting.ElementCompositionPreview: for now a probe. Every member logs its call (with the elements and
// objects it was given) and fails with E_NOTIMPL, so the application's use of it can be read from the log before the
// members are built on Uno's composition. Composition objects of another compositor (Wine's Windows.UI.Composition)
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

    static int Probe(string member, string args)
    {
        Ccw.Log($"ElementCompositionPreview.{member}({args}): not implemented yet (probe)");
        return E_NOTIMPL;
    }

    public int GetElementVisual(IntPtr element, IntPtr* result)
    { *result = IntPtr.Zero; return Probe("GetElementVisual", Describe(element)); }

    public int GetElementChildVisual(IntPtr element, IntPtr* result)
    { *result = IntPtr.Zero; return Probe("GetElementChildVisual", Describe(element)); }

    public int SetElementChildVisual(IntPtr element, IntPtr visual)
        => Probe("SetElementChildVisual", $"{Describe(element)}, {Describe(visual)}");

    public int GetScrollViewerManipulationPropertySet(IntPtr scrollViewer, IntPtr* result)
    { *result = IntPtr.Zero; return Probe("GetScrollViewerManipulationPropertySet", Describe(scrollViewer)); }

    public int SetImplicitShowAnimation(IntPtr element, IntPtr animation)
        => Probe("SetImplicitShowAnimation", $"{Describe(element)}, {Describe(animation)}");

    public int SetImplicitHideAnimation(IntPtr element, IntPtr animation)
        => Probe("SetImplicitHideAnimation", $"{Describe(element)}, {Describe(animation)}");

    public int SetIsTranslationEnabled(IntPtr element, byte value)
        => Probe("SetIsTranslationEnabled", $"{Describe(element)}, {value != 0}");

    public int GetPointerPositionPropertySet(IntPtr targetElement, IntPtr* result)
    { *result = IntPtr.Zero; return Probe("GetPointerPositionPropertySet", Describe(targetElement)); }

    public int SetAppWindowContent(IntPtr appWindow, IntPtr xamlContent)
        => Probe("SetAppWindowContent", $"{Describe(appWindow)}, {Describe(xamlContent)}");

    public int GetAppWindowContent(IntPtr appWindow, IntPtr* result)
    { *result = IntPtr.Zero; return Probe("GetAppWindowContent", Describe(appWindow)); }
}
