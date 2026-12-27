// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Composition.CompositionPath: a drawing an application makes with Win2D (CanvasGeometry) and gives to a shape. The geometry is a native
// object that hands out an ID2D1Geometry (IGeometrySource2DInterop). That writes its figures, as lines and Bezier curves (ID2D1Geometry.Simplify),
// into Uno's own path builder.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Uno.UI.Composition.Drawing;
using Windows.Graphics;
using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

public unsafe partial class UI_Composition_CompositionPath_Factory
{
    static readonly Guid IID_IGeometrySource2DInterop = new("0657af73-53fd-47cf-84ff-c8492d2a80a3");

    int IUI_Composition_ICompositionPathFactory_Abi.Create(IntPtr source, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (source == IntPtr.Zero || Ccw.QueryInterface(source, IID_IGeometrySource2DInterop, out var interop) < 0) return CompositionStatics.E_INVALIDARG;
        try
        {
            IntPtr geometry;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)interop)[3])(interop, &geometry);
            if (hr < 0) return hr;
            try { *result = Boxing.BoxAs(new Muc.CompositionPath((IGeometrySource2D)GeometrySink.Read(geometry)), Iids.UI_Composition_ICompositionPath); }
            finally { Ccw.ComRelease(geometry); }
            return 0;
        }
        finally { Ccw.ComRelease(interop); }
    }
}

/* ID2D1SimplifiedGeometrySink over a path builder, for the length of one call: it lies on the stack and is not counted */
sealed unsafe class GeometrySink
{
    struct Bezier { public System.Numerics.Vector2 A, B, C; }

    /* Direct2D's own default, in the drawing's units */
    const float Tolerance = 0.25f;

    /* Uno's own way to its path builder is internal */
    static readonly System.Reflection.PropertyInfo current = typeof(Muc.Compositor).Assembly.GetTypes().Concat(typeof(IGeometry).Assembly.GetTypes())
        .First(t => t.FullName == "Uno.UI.Composition.Drawing.GeometryFactory").GetProperty("Current", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!;

    readonly IPathBuilder builder = ((IGeometryFactory)current.GetValue(null)!).CreatePathBuilder();

    /* the figures of a native ID2D1Geometry */
    internal static IGeometry Read(IntPtr geometry)
    {
        var self = new GeometrySink();
        var handle = GCHandle.Alloc(self);
        var sink = stackalloc IntPtr[2];
        sink[0] = vtbl;
        sink[1] = GCHandle.ToIntPtr(handle);
        try { Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, int, void*, float, void*, int>)(*(IntPtr**)geometry)[9])(geometry, 0, null, Tolerance, sink)); }
        finally { handle.Free(); }
        return self.builder.Build();
    }

    static readonly IntPtr vtbl = MakeVtbl();

    static IntPtr MakeVtbl()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(GeometrySink), sizeof(IntPtr) * 10);
        v[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, Guid*, IntPtr*, int>)&Query;
        v[1] = v[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, uint>)&Count;
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, int, void>)&SetFillMode;
        v[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, int, void>)&SetSegmentFlags;
        v[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, System.Numerics.Vector2, int, void>)&BeginFigure;
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, System.Numerics.Vector2*, uint, void>)&AddLines;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, Bezier*, uint, void>)&AddBeziers;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, int, void>)&EndFigure;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, int>)&Close;
        return (IntPtr)v;
    }

    static IPathBuilder Builder(IntPtr* sink) => ((GeometrySink)GCHandle.FromIntPtr(sink[1]).Target!).builder;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Query(IntPtr* sink, Guid* iid, IntPtr* result)
    {
        var known = *iid == Ccw.IID_IUnknown || *iid == new Guid("2cd9069e-12e2-11dc-9fed-001143a055f9");
        *result = known ? (IntPtr)sink : IntPtr.Zero;
        return known ? 0 : unchecked((int)0x80004002);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static uint Count(IntPtr* sink) => 1;
    /* D2D1_FILL_MODE: alternate, winding */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static void SetFillMode(IntPtr* sink, int mode) => Builder(sink).FillRule = mode == 0 ? GeometryFillRule.EvenOdd : GeometryFillRule.NonZero;
    /* segments without a stroke or with round joins: Uno's shapes have no such thing */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static void SetSegmentFlags(IntPtr* sink, int flags) { }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static void BeginFigure(IntPtr* sink, System.Numerics.Vector2 start, int begin) => Builder(sink).MoveTo(start);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static void AddLines(IntPtr* sink, System.Numerics.Vector2* points, uint count)
    {
        var builder = Builder(sink);
        for (var i = 0u; i < count; i++) builder.LineTo(points[i]);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static void AddBeziers(IntPtr* sink, Bezier* beziers, uint count)
    {
        var builder = Builder(sink);
        for (var i = 0u; i < count; i++) builder.CubicTo(beziers[i].A, beziers[i].B, beziers[i].C);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static void EndFigure(IntPtr* sink, int end) { if (end != 0) Builder(sink).Close(); }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Close(IntPtr* sink) => 0;
}
