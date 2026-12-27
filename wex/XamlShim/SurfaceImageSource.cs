// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Media.Imaging.SurfaceImageSource over Uno's WriteableBitmap. The application draws with its own
// Direct3D 11 device through ISurfaceImageSourceNative: BeginDraw hands out a render-target texture of the update
// rectangle, EndDraw copies it to a staging texture, reads it back and writes the rows into the bitmap (premultiplied
// BGRA, Uno's surface format; alpha 255 for an opaque source). Through ISurfaceImageSourceNativeWithD2D the device may be
// a Direct2D one (Win2D's CanvasImageSource): the update object is then a device context that draws on that texture.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Imaging = Microsoft.UI.Xaml.Media.Imaging;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Media_Imaging_SurfaceImageSource
{
    const int E_INVALIDARG = unchecked((int)0x80070057), E_NOINTERFACE = unchecked((int)0x80004002),
              E_POINTER = unchecked((int)0x80004003), E_FAIL = unchecked((int)0x80004005),
              E_NOTIMPL = unchecked((int)0x80004001), E_ILLEGAL_METHOD_CALL = unchecked((int)0x8000000e);

    static readonly Guid IID_ISurfaceImageSourceNative = new("f2e9edc1-d307-4525-9886-0fafaa44163c");
    static readonly Guid IID_ISurfaceImageSourceNativeWithD2D = new("54298223-41e1-4a41-9c08-02e8256864a1");
    static readonly Guid IID_ID3D11Device = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");
    static readonly Guid IID_IDXGISurface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    static readonly Guid IID_ID2D1Device2 = new("a44472e1-8dfb-4e60-8492-6e2861c9ca8b");

    static readonly IntPtr nativeVtbl = MakeNativeVtbl(), d2dVtbl = MakeD2DVtbl();

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(IID_ISurfaceImageSourceNative, nativeVtbl, _ => true), (IID_ISurfaceImageSourceNativeWithD2D, d2dVtbl, _ => true)];

    internal int Width, Height;
    internal bool Opaque;

    /* the bitmap holds the top left of a very large source only (Snipping Tool asks for 2097152 square and draws near
     * the origin); BeginDraw fails with E_NOTIMPL for an update wholly outside it and clips one that crosses its edge */
    internal const int Backing = 4096;
    internal int BackingWidth => Math.Min(Width, Backing);
    internal int BackingHeight => Math.Min(Height, Backing);
    byte[]? pixels;
    IntPtr d3d;                 /* ID3D11Device of the application's device */
    IntPtr d2d;                 /* the application's ID2D1Device2, when it gave one */
    IntPtr drawing;             /* the texture handed out by BeginDraw, until EndDraw */
    IntPtr canvas;              /* the ID2D1DeviceContext on it, when that was handed out */
    RECT update;

    Imaging.WriteableBitmap Bitmap => (Imaging.WriteableBitmap)UnoObject!;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }
    [StructLayout(LayoutKind.Sequential)] struct MAPPED_SUBRESOURCE { public byte* Data; public uint RowPitch, DepthPitch; }

    static UI_Xaml_Media_Imaging_SurfaceImageSource Self(IntPtr block) => (UI_Xaml_Media_Imaging_SurfaceImageSource)Ccw.Target(block);

    static IntPtr MakeNativeVtbl()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Xaml_Media_Imaging_SurfaceImageSource), sizeof(IntPtr) * 6);
        var inspectable = stackalloc IntPtr[6];
        Ccw.FillInspectable(inspectable);
        v[0] = inspectable[0];
        v[1] = inspectable[1];
        v[2] = inspectable[2];
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&SetDevice;
        v[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, RECT, IntPtr*, POINT*, int>)&BeginDraw;
        v[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&EndDraw;
        return (IntPtr)v;
    }

    static IntPtr MakeD2DVtbl()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Xaml_Media_Imaging_SurfaceImageSource), sizeof(IntPtr) * 8);
        var inspectable = stackalloc IntPtr[6];
        Ccw.FillInspectable(inspectable);
        v[0] = inspectable[0];
        v[1] = inspectable[1];
        v[2] = inspectable[2];
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&SetDevice;
        v[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, RECT*, Guid*, IntPtr*, POINT*, int>)&BeginDrawD2D;
        v[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&EndDraw;
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&SuspendDraw;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&ResumeDraw;
        return (IntPtr)v;
    }

    /* SetDevice(IDXGIDevice or, through the D2D interface, an ID2D1Device, whose DXGI device is asked) */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetDevice(IntPtr block, IntPtr device)
    {
        var self = Self(block);
        IntPtr d3d = IntPtr.Zero, d2d = IntPtr.Zero;
        if (device != IntPtr.Zero && Ccw.QueryInterface(device, IID_ID3D11Device, out d3d) < 0)
        {
            if (Ccw.QueryInterface(device, IID_ID2D1Device2, out d2d) >= 0)
            {
                IntPtr dxgi;
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)d2d)[14 /* GetDxgiDevice */])(d2d, &dxgi) >= 0)
                {
                    if (Ccw.QueryInterface(dxgi, IID_ID3D11Device, out d3d) < 0) d3d = IntPtr.Zero;
                    Ccw.ComRelease(dxgi);
                }
            }
            if (d3d == IntPtr.Zero)
            {
                if (d2d != IntPtr.Zero) Ccw.ComRelease(d2d);
                Ccw.Log("SurfaceImageSource.SetDevice: neither a Direct3D 11 device nor a Direct2D device over one");
                return E_INVALIDARG;
            }
        }
        lock (self)
        {
            if (self.d3d != IntPtr.Zero) Ccw.ComRelease(self.d3d);
            if (self.d2d != IntPtr.Zero) Ccw.ComRelease(self.d2d);
            (self.d3d, self.d2d) = (d3d, d2d);
        }
        if (Ccw.Calls) Ccw.Log($"SurfaceImageSource.SetDevice {device:x}: {d3d:x}");
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int BeginDraw(IntPtr block, RECT rect, IntPtr* surface, POINT* offset) => Self(block).Begin(rect, IID_IDXGISurface, surface, offset);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int BeginDrawD2D(IntPtr block, RECT* rect, Guid* iid, IntPtr* updateObject, POINT* offset)
    {
        if (rect == null || iid == null) return E_POINTER;
        return Self(block).Begin(*rect, *iid, updateObject, offset);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int EndDraw(IntPtr block) => Self(block).End();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SuspendDraw(IntPtr block) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ResumeDraw(IntPtr block) => 0;

    int Begin(RECT rect, Guid iid, IntPtr* result, POINT* offset)
    {
        if (result == null || offset == null) return E_POINTER;
        *result = IntPtr.Zero;
        lock (this)
        {
            if (d3d == IntPtr.Zero) return E_FAIL;
            if (drawing != IntPtr.Zero) return E_ILLEGAL_METHOD_CALL;
            if (rect.Left < 0 || rect.Top < 0 || rect.Right > Width || rect.Bottom > Height || rect.Left >= rect.Right || rect.Top >= rect.Bottom)
                return E_INVALIDARG;
            /* inside the source but wholly outside the backing: nothing could be shown, so the call fails (not silently
             * dropped); an update that crosses the backing's edge draws its part inside and logs the rest */
            if (rect.Left >= BackingWidth || rect.Top >= BackingHeight)
            {
                Ccw.Log($"SurfaceImageSource.BeginDraw ({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) of {Width}x{Height}: outside the {BackingWidth}x{BackingHeight} backing, not supported");
                return E_NOTIMPL;
            }
            if (rect.Right > BackingWidth || rect.Bottom > BackingHeight)
                Ccw.Log($"SurfaceImageSource.BeginDraw ({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) of {Width}x{Height}: only the part inside the {BackingWidth}x{BackingHeight} backing is shown");
            if (iid != IID_IDXGISurface && d2d == IntPtr.Zero)
            {
                Ccw.Log($"SurfaceImageSource.BeginDraw: update object {iid} not supported");
                return E_NOINTERFACE;
            }
            var desc = new TEXTURE2D_DESC
            {
                Width = (uint)(rect.Right - rect.Left), Height = (uint)(rect.Bottom - rect.Top), MipLevels = 1, ArraySize = 1,
                Format = 87 /* B8G8R8A8_UNORM */, SampleCount = 1, Usage = 0 /* default */, BindFlags = 0x20 | 0x8 /* render target, shader resource */,
            };
            IntPtr texture;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, void*, IntPtr*, int>)(*(IntPtr**)d3d)[5])(d3d, &desc, null, &texture);
            if (hr < 0) { Ccw.Log($"SurfaceImageSource.BeginDraw: CreateTexture2D {hr:x8}"); return hr; }
            hr = Ccw.QueryInterface(texture, IID_IDXGISurface, out IntPtr dxgi);
            if (hr < 0) { Ccw.ComRelease(texture); return hr; }
            if (iid != IID_IDXGISurface)
            {
                hr = Canvas(dxgi, iid, out canvas, out var handed);
                Ccw.ComRelease(dxgi);
                if (hr < 0) { Ccw.ComRelease(texture); Ccw.Log($"SurfaceImageSource.BeginDraw: update object {iid}: {hr:x8}"); return hr; }
                dxgi = handed;
            }
            drawing = texture;
            update = rect;
            *result = dxgi;
            offset->X = offset->Y = 0;
        }
        if (Ccw.Calls) Ccw.Log($"SurfaceImageSource.BeginDraw ({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom}) of {Width}x{Height}");
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)] struct BITMAP_PROPERTIES1 { public uint Format, AlphaMode; public float DpiX, DpiY; public uint Options; public IntPtr ColorContext; }

    /* a device context of the application's Direct2D device that draws on the surface, begun; the application draws and calls EndDraw of the source, not of
     * the context */
    int Canvas(IntPtr surface, Guid iid, out IntPtr context, out IntPtr handed)
    {
        handed = context = IntPtr.Zero;
        IntPtr c, bitmap;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)d2d)[4 /* CreateDeviceContext */])(d2d, 0, &c);
        if (hr < 0) return hr;
        var v = *(IntPtr**)c;
        var properties = new BITMAP_PROPERTIES1 { Format = 87, AlphaMode = 1 /* premultiplied */, DpiX = 96, DpiY = 96, Options = 1 | 2 /* a target, not drawn itself */ };
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, BITMAP_PROPERTIES1*, IntPtr*, int>)v[62 /* CreateBitmapFromDxgiSurface */])(c, surface, &properties, &bitmap);
        if (hr >= 0)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)v[74 /* SetTarget */])(c, bitmap);
            Ccw.ComRelease(bitmap);
            hr = Ccw.QueryInterface(c, iid, out handed);
        }
        if (hr < 0) { Ccw.ComRelease(c); return hr; }
        ((delegate* unmanaged[Stdcall]<IntPtr, void>)v[48 /* BeginDraw */])(c);
        context = c;
        return 0;
    }

    int End()
    {
        IntPtr texture, staging = IntPtr.Zero, context = IntPtr.Zero, drawn;
        RECT rect;
        lock (this)
        {
            if ((texture = drawing) == IntPtr.Zero) return E_ILLEGAL_METHOD_CALL;
            drawing = IntPtr.Zero;
            drawn = canvas;
            canvas = IntPtr.Zero;
            rect = update;
        }
        int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top, hr;
        if (drawn != IntPtr.Zero)
        {
            var v = *(IntPtr**)drawn;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, ulong*, ulong*, int>)v[49 /* EndDraw */])(drawn, null, null);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)v[74 /* SetTarget */])(drawn, IntPtr.Zero);
            Ccw.ComRelease(drawn);
            if (hr < 0) { Ccw.ComRelease(texture); Ccw.Log($"SurfaceImageSource.EndDraw: {hr:x8}"); return hr; }
        }
        try
        {
            var desc = new TEXTURE2D_DESC
            {
                Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = 87, SampleCount = 1,
                Usage = 3 /* staging */, CPUAccessFlags = 0x20000 /* read */,
            };
            var dv = *(IntPtr**)d3d;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, void*, IntPtr*, int>)dv[5])(d3d, &desc, null, &staging)) < 0) return hr;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)dv[40])(d3d, &context);
            var cv = *(IntPtr**)context;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)cv[47])(context, staging, texture);
            MAPPED_SUBRESOURCE mapped;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, MAPPED_SUBRESOURCE*, int>)cv[14])(context, staging, 0, 1 /* read */, 0, &mapped)) < 0)
                return hr;
            lock (this)
            {
                /* the part of the update inside the bitmap (see Backing) */
                int cw = Math.Min(rect.Right, BackingWidth) - rect.Left, ch = Math.Min(rect.Bottom, BackingHeight) - rect.Top;
                pixels ??= new byte[BackingWidth * BackingHeight * 4];
                if (cw > 0 && ch > 0)
                    fixed (byte* dst = pixels)
                        for (int y = 0; y < ch; y++)
                        {
                            byte* row = dst + ((long)(rect.Top + y) * BackingWidth + rect.Left) * 4;
                            System.Buffer.MemoryCopy(mapped.Data + (long)mapped.RowPitch * y, row, cw * 4, cw * 4);
                            if (Opaque)
                                for (int x = 3; x < cw * 4; x += 4) row[x] = 255;
                        }
            }
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)cv[15])(context, staging, 0);
        }
        finally
        {
            if (context != IntPtr.Zero) Ccw.ComRelease(context);
            if (staging != IntPtr.Zero) Ccw.ComRelease(staging);
            Ccw.ComRelease(texture);
        }
        Show();
        if (Ccw.Calls) Ccw.Log($"SurfaceImageSource.EndDraw ({rect.Left},{rect.Top}) {w}x{h}");
        return 0;
    }

    void Show()
    {
        var bitmap = Bitmap;
        using (var target = bitmap.PixelBuffer.AsStream())
            target.Write(pixels!, 0, (int)Math.Min(pixels!.Length, target.Length));
        bitmap.Invalidate();
    }
}

/* An image brush over a source larger than its backing bitmap (see Backing) would stretch the backing over the whole
 * source's place: the brush is scaled so the backing covers only its part, the top left of the source. Fill maps the
 * source onto the brushed area (Snipping Tool's editor: a 2097152 square source on a 2097152 square grid); None with
 * top left alignment needs no scale; the other stretch and alignment modes are drawn as before (logged). */
public unsafe partial class UI_Xaml_Media_ImageBrush
{
    int IUI_Xaml_Media_IImageBrush_Abi.put_ImageSource(IntPtr value)
    {
        var brush = (Microsoft.UI.Xaml.Media.ImageBrush)UnoObject!;
        var source = Boxing.Unbox(value);
        brush.ImageSource = (Microsoft.UI.Xaml.Media.ImageSource?)source;
        var sis = source == null ? null : Ccw.Wrapped(source) as UI_Xaml_Media_Imaging_SurfaceImageSource;
        if (sis == null || (sis.BackingWidth == sis.Width && sis.BackingHeight == sis.Height)) return 0;
        double sx = (double)sis.BackingWidth / sis.Width, sy = (double)sis.BackingHeight / sis.Height;
        var stretch = brush.Stretch;
        bool topLeft = brush.AlignmentX == Microsoft.UI.Xaml.Media.AlignmentX.Left &&
                       brush.AlignmentY == Microsoft.UI.Xaml.Media.AlignmentY.Top;
        if (stretch == Microsoft.UI.Xaml.Media.Stretch.Fill)
            /* Uno's composition brush applies RelativeTransform (not Transform); a scale about the origin is the same */
            brush.RelativeTransform = new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = sx, ScaleY = sy };
        else if (!(stretch == Microsoft.UI.Xaml.Media.Stretch.None && topLeft))
            Ccw.Log($"ImageBrush: a {sis.Width}x{sis.Height} SurfaceImageSource (backing {sis.BackingWidth}x{sis.BackingHeight}) with stretch {stretch}, alignment {brush.AlignmentX} {brush.AlignmentY} is drawn from its backing alone");
        if (Ccw.Calls) Ccw.Log($"ImageBrush over a {sis.Width}x{sis.Height} SurfaceImageSource: stretch {stretch}, scale {sx},{sy}");
        return 0;
    }
}

public unsafe partial class UI_Xaml_Media_Imaging_SurfaceImageSource_Factory
{
    const int E_INVALIDARG = unchecked((int)0x80070057);

    int IUI_Xaml_Media_Imaging_ISurfaceImageSourceFactory_Abi.CreateInstanceWithDimensions(int pixelWidth, int pixelHeight, IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Create(pixelWidth, pixelHeight, false, outer, inner, result);

    int IUI_Xaml_Media_Imaging_ISurfaceImageSourceFactory_Abi.CreateInstanceWithDimensionsAndOpacity(int pixelWidth, int pixelHeight, byte isOpaque, IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Create(pixelWidth, pixelHeight, isOpaque != 0, outer, inner, result);

    static int Create(int width, int height, bool opaque, IntPtr outer, IntPtr* inner, IntPtr* result)
    {
        if (inner != null) *inner = IntPtr.Zero;
        *result = IntPtr.Zero;
        if (width <= 0 || height <= 0) return E_INVALIDARG;
        var bitmap = new Imaging.WriteableBitmap(Math.Min(width, UI_Xaml_Media_Imaging_SurfaceImageSource.Backing),
                                                 Math.Min(height, UI_Xaml_Media_Imaging_SurfaceImageSource.Backing));
        if (Ccw.Calls) Ccw.Log($"SurfaceImageSource {width}x{height}{(opaque ? " opaque" : "")}");
        return Shim.Compose(new UI_Xaml_Media_Imaging_SurfaceImageSource { UnoObject = bitmap, Width = width, Height = height, Opaque = opaque },
                            outer, inner, result);
    }
}
