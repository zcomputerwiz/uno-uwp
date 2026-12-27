// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.IElementFactory: a DataTemplate or DataTemplateSelector makes and takes back elements for a control of the application's own that
// shows its content itself. Uno has the working classes in Microsoft.UI.Xaml.Controls (those of WinUI 2's repeater); ItemTemplateWrapper there gives an
// element of the same parent back first, as Windows does.
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;
using MuxControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_ElementFactoryGetArgs_Factory
{
    int IUI_Xaml_IElementFactoryGetArgsFactory_Abi.CreateInstance(IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Shim.Compose(new UI_Xaml_ElementFactoryGetArgs { UnoObject = new MuxControls.ElementFactoryGetArgs() }, outer, inner, result);
}

public unsafe partial class UI_Xaml_ElementFactoryRecycleArgs_Factory
{
    int IUI_Xaml_IElementFactoryRecycleArgsFactory_Abi.CreateInstance(IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Shim.Compose(new UI_Xaml_ElementFactoryRecycleArgs { UnoObject = new MuxControls.ElementFactoryRecycleArgs() }, outer, inner, result);
}

static unsafe class ElementFactories
{
    const int E_INVALIDARG = unchecked((int)0x80070057);

    internal static int Get(Func<object?, Mux.DataTemplate?> choose, IntPtr args, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(args) is not MuxControls.ElementFactoryGetArgs get) return E_INVALIDARG;
        /* a selector that chooses none gives no element */
        if (choose(get.Data) is { } template)
            *result = Boxing.BoxAs(new MuxControls.ItemTemplateWrapper(template).GetElement(get), Iids.UI_Xaml_IUIElement);
        return 0;
    }

    /* the element goes back to the template that made it */
    internal static int Recycle(IntPtr args)
    {
        if (Boxing.Unbox(args) is not MuxControls.ElementFactoryRecycleArgs { Element: { } element } recycle) return E_INVALIDARG;
        if (element.GetValue(MuxControls.RecyclePool.OriginTemplateProperty) is Mux.DataTemplate template)
            new MuxControls.ItemTemplateWrapper(template).RecycleElement(recycle);
        return 0;
    }
}

public unsafe partial class UI_Xaml_DataTemplate
{
    int IUI_Xaml_IElementFactory_Abi.GetElement(IntPtr args, IntPtr* result) => ElementFactories.Get(_ => (Mux.DataTemplate)UnoObject!, args, result);
    int IUI_Xaml_IElementFactory_Abi.RecycleElement(IntPtr args) => ElementFactories.Recycle(args);
}

public unsafe partial class UI_Xaml_Controls_DataTemplateSelector
{
    /* the choice for the item alone, else the one with a container, which is none here */
    int IUI_Xaml_IElementFactory_Abi.GetElement(IntPtr args, IntPtr* result) => ElementFactories.Get(Choose, args, result);
    int IUI_Xaml_IElementFactory_Abi.RecycleElement(IntPtr args) => ElementFactories.Recycle(args);

    Mux.DataTemplate? Choose(object? data)
    {
        var item = Boxing.BoxObject(data);
        try
        {
            IntPtr chosen;
            Marshal.ThrowExceptionForHR(((IUI_Xaml_Controls_IDataTemplateSelector2_Abi)this).SelectTemplateForItem(item, &chosen));
            if (chosen == IntPtr.Zero) Marshal.ThrowExceptionForHR(((IUI_Xaml_Controls_IDataTemplateSelector_Abi)this).SelectTemplate(item, IntPtr.Zero, &chosen));
            try { return Boxing.Unbox(chosen) as Mux.DataTemplate; }
            finally { if (chosen != IntPtr.Zero) Ccw.ComRelease(chosen); }
        }
        finally { if (item != IntPtr.Zero) Ccw.ComRelease(item); }
    }
}
