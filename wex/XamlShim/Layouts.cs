// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Layouts of the application's own for an ItemsRepeater: classes derived from WinUI 2's VirtualizingLayout and
// NonVirtualizingLayout. Uno's repeater measures and arranges through its layout class; the stand-in of the application's
// class (NativeControls) derives from one of these, which call the application's overrides (IVirtualizingLayoutOverrides,
// INonVirtualizingLayoutOverrides). The application's call to its base comes back here and is Uno's.
using System.Runtime.InteropServices;
using MuxControls = Microsoft.UI.Xaml.Controls;
using Size = Windows.Foundation.Size;

namespace XamlShim.Abi;

/* the overrides that run now for one layout: (name, context); the base's member is wanted when the pair is there. The context
 * is part of it, because one layout may serve several repeaters, one inside another. */
sealed class LayoutCalls
{
    readonly List<(string Name, object Context)> running = [];

    internal unsafe bool Run(object self, string name, object context, Guid overridesIid, Guid contextIid, Func<IntPtr, IntPtr, int> call)
    {
        foreach (var (n, c) in running) if (n == name && ReferenceEquals(c, context)) return false;
        var native = NativeControls.NativeOf(self);
        if (native == IntPtr.Zero || Ccw.QueryInterface(native, overridesIid, out var overrides) < 0) return false;
        IntPtr abi = IntPtr.Zero;
        running.Add((name, context));
        try
        {
            abi = Boxing.BoxAs(context, contextIid);
            int hr = call(overrides, abi);
            if (hr < 0) Ccw.Log($"{name} of {self.GetType().FullName}: {hr:x8}");
            Marshal.ThrowExceptionForHR(hr);
            return true;
        }
        finally
        {
            running.RemoveAt(running.Count - 1);
            if (abi != IntPtr.Zero) Ccw.ComRelease(abi);
            Ccw.ComRelease(overrides);
        }
    }

    internal static Foundation_Size ToAbi(Size size) => (Foundation_Size)StructConvert.ToAbi(size, typeof(Foundation_Size));
    internal static Size ToUno(Foundation_Size size) => (Size)StructConvert.ToUno(size, typeof(Size));
}

public unsafe class VirtualizingLayoutStandIn : MuxControls.VirtualizingLayout
{
    readonly LayoutCalls calls = new();

    bool Run(string name, object context, Func<IntPtr, IntPtr, int> call) =>
        calls.Run(this, name, context, Iids.Microsoft_UI_Xaml_Controls_IVirtualizingLayoutOverrides,
                  Iids.Microsoft_UI_Xaml_Controls_IVirtualizingLayoutContext, call);

    protected internal override void InitializeForContextCore(MuxControls.VirtualizingLayoutContext context)
    {
        if (!Run("InitializeForContextCore", context, Microsoft_UI_Xaml_Controls_IVirtualizingLayoutOverrides_Call.InitializeForContextCore))
            base.InitializeForContextCore(context);
    }

    protected internal override void UninitializeForContextCore(MuxControls.VirtualizingLayoutContext context)
    {
        if (!Run("UninitializeForContextCore", context, Microsoft_UI_Xaml_Controls_IVirtualizingLayoutOverrides_Call.UninitializeForContextCore))
            base.UninitializeForContextCore(context);
    }

    protected internal override Size MeasureOverride(MuxControls.VirtualizingLayoutContext context, Size availableSize)
    {
        Foundation_Size available = LayoutCalls.ToAbi(availableSize), result = default;
        return Run("MeasureOverride", context, (o, c) =>
        {
            Foundation_Size r;
            int hr = Microsoft_UI_Xaml_Controls_IVirtualizingLayoutOverrides_Call.MeasureOverride(o, c, available, &r);
            result = r;
            return hr;
        }) ? LayoutCalls.ToUno(result) : base.MeasureOverride(context, availableSize);
    }

    protected internal override Size ArrangeOverride(MuxControls.VirtualizingLayoutContext context, Size finalSize)
    {
        Foundation_Size final = LayoutCalls.ToAbi(finalSize), result = default;
        return Run("ArrangeOverride", context, (o, c) =>
        {
            Foundation_Size r;
            int hr = Microsoft_UI_Xaml_Controls_IVirtualizingLayoutOverrides_Call.ArrangeOverride(o, c, final, &r);
            result = r;
            return hr;
        }) ? LayoutCalls.ToUno(result) : base.ArrangeOverride(context, finalSize);
    }

    /* OnItemsChangedCore stays Uno's (it measures again): its event arguments (NotifyCollectionChangedEventArgs) have no
     * shim yet. A layout that keeps something per item is not told. */
}

public unsafe class NonVirtualizingLayoutStandIn : MuxControls.NonVirtualizingLayout
{
    readonly LayoutCalls calls = new();

    bool Run(string name, object context, Guid contextIid, Func<IntPtr, IntPtr, int> call) =>
        calls.Run(this, name, context, Iids.Microsoft_UI_Xaml_Controls_INonVirtualizingLayoutOverrides, contextIid, call);

    protected internal override void InitializeForContextCore(MuxControls.LayoutContext context)
    {
        if (!Run("InitializeForContextCore", context, Iids.Microsoft_UI_Xaml_Controls_ILayoutContext,
                 Microsoft_UI_Xaml_Controls_INonVirtualizingLayoutOverrides_Call.InitializeForContextCore))
            base.InitializeForContextCore(context);
    }

    protected internal override void UninitializeForContextCore(MuxControls.LayoutContext context)
    {
        if (!Run("UninitializeForContextCore", context, Iids.Microsoft_UI_Xaml_Controls_ILayoutContext,
                 Microsoft_UI_Xaml_Controls_INonVirtualizingLayoutOverrides_Call.UninitializeForContextCore))
            base.UninitializeForContextCore(context);
    }

    protected internal override Size MeasureOverride(MuxControls.NonVirtualizingLayoutContext context, Size availableSize)
    {
        Foundation_Size available = LayoutCalls.ToAbi(availableSize), result = default;
        return Run("MeasureOverride", context, Iids.Microsoft_UI_Xaml_Controls_INonVirtualizingLayoutContext, (o, c) =>
        {
            Foundation_Size r;
            int hr = Microsoft_UI_Xaml_Controls_INonVirtualizingLayoutOverrides_Call.MeasureOverride(o, c, available, &r);
            result = r;
            return hr;
        }) ? LayoutCalls.ToUno(result) : base.MeasureOverride(context, availableSize);
    }

    protected internal override Size ArrangeOverride(MuxControls.NonVirtualizingLayoutContext context, Size finalSize)
    {
        Foundation_Size final = LayoutCalls.ToAbi(finalSize), result = default;
        return Run("ArrangeOverride", context, Iids.Microsoft_UI_Xaml_Controls_INonVirtualizingLayoutContext, (o, c) =>
        {
            Foundation_Size r;
            int hr = Microsoft_UI_Xaml_Controls_INonVirtualizingLayoutOverrides_Call.ArrangeOverride(o, c, final, &r);
            result = r;
            return hr;
        }) ? LayoutCalls.ToUno(result) : base.ArrangeOverride(context, finalSize);
    }
}

/* the children of a non-virtualizing layout: IVectorView<UIElement> */
public unsafe partial class Microsoft_UI_Xaml_Controls_NonVirtualizingLayoutContext
{
    int IMicrosoft_UI_Xaml_Controls_INonVirtualizingLayoutContext_Abi.get_Children(IntPtr* result)
    {
        var children = ((MuxControls.NonVirtualizingLayoutContext)UnoObject!).Children;
        *result = VectorShim.View(new AbiList<Microsoft.UI.Xaml.UIElement>(children.ToList()), ("Windows.UI.Xaml.UIElement", Iids.UI_Xaml_IUIElement));
        return 0;
    }
}
