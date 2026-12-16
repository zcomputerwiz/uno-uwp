// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Controls.SwapChainPanel over Uno's (a Grid that draws nothing of its own). The application presents to
// its Direct3D 11 composition swap chain, set through ISwapChainPanelNative. A timer of the panel's thread looks at the
// swap chain's present count; a new frame, in the last back buffer after a flip, is read back into a bitmap that the
// panel's background shows below its children, at the place the swap chain's matrix gives it.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Media = Microsoft.UI.Xaml.Media;
using Imaging = Microsoft.UI.Xaml.Media.Imaging;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Controls_SwapChainPanel
{
    static readonly Guid IID_ISwapChainPanelNative = new("f92f19d2-3ade-45a6-a20c-f6f1ea90554b");
    static readonly Guid IID_IDXGISwapChain2 = new("a8be2ac4-199f-4946-b331-79599fb98de7");
    static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    static readonly IntPtr nativeVtbl = MakeNativeVtbl();

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(IID_ISwapChainPanelNative, nativeVtbl, _ => true)];

    static IntPtr MakeNativeVtbl()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Xaml_Controls_SwapChainPanel), sizeof(IntPtr) * 4);
        var inspectable = stackalloc IntPtr[6];
        Ccw.FillInspectable(inspectable);
        v[0] = inspectable[0];
        v[1] = inspectable[1];
        v[2] = inspectable[2];
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&SetSwapChain;
        return (IntPtr)v;
    }

    Microsoft.UI.Xaml.Controls.SwapChainPanel Panel => (Microsoft.UI.Xaml.Controls.SwapChainPanel)UnoObject!;
    float Scale => (float)(Panel.XamlRoot?.RasterizationScale ?? 1.0);

    int IUI_Xaml_Controls_ISwapChainPanel_Abi.get_CompositionScaleX(float* result) { *result = Scale; return 0; }
    int IUI_Xaml_Controls_ISwapChainPanel_Abi.get_CompositionScaleY(float* result) { *result = Scale; return 0; }

    IntPtr chain;                       /* IDXGISwapChain2 */
    uint shown;                         /* the present count of the frame on the panel */
    int idle;
    bool refused;
    Microsoft.UI.Xaml.DispatcherTimer? timer;
    Imaging.WriteableBitmap? bitmap;
    byte[] pixels = [];

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetSwapChain(IntPtr block, IntPtr swapChain)
    {
        try { return ((UI_Xaml_Controls_SwapChainPanel)Ccw.Target(block)).Set(swapChain); }
        catch (Exception e) { Ccw.Log($"SwapChainPanel.SetSwapChain: {e}"); return e.HResult; }
    }

    int Set(IntPtr swapChain)
    {
        IntPtr next = IntPtr.Zero;
        if (swapChain != IntPtr.Zero && Ccw.QueryInterface(swapChain, IID_IDXGISwapChain2, out next) is var hr && hr < 0) return hr;
        if (chain != IntPtr.Zero) Ccw.ComRelease(chain);
        chain = next;
        shown = 0;
        refused = false;
        if (Ccw.Calls) Ccw.Log($"SwapChainPanel {Panel.Name}.SetSwapChain {swapChain:x}");
        if (chain == IntPtr.Zero)
        {
            timer?.Stop();
            bitmap = null;
            Panel.Background = null;
            return 0;
        }
        if (timer == null)
        {
            timer = new Microsoft.UI.Xaml.DispatcherTimer();
            timer.Tick += (_, _) => Tick();
            Panel.Loaded += (_, _) => { if (chain != IntPtr.Zero) timer.Start(); };
            Panel.Unloaded += (_, _) => timer.Stop();
        }
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Start();
        return 0;
    }

    /* the self-test's look at the panel: its first pixel as 0xaarrggbb */
    internal uint Look()
    {
        Tick();
        return pixels.Length < 4 ? 0 : BitConverter.ToUInt32(pixels, 0);
    }

    void Tick()
    {
        if (chain == IntPtr.Zero || refused) return;
        uint count;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)chain)[17])(chain, &count);
        if (hr < 0 || count == shown)
        {
            /* half a second without a frame: look less often */
            if (++idle == 30) timer!.Interval = TimeSpan.FromMilliseconds(50);
            return;
        }
        if (idle >= 30) timer!.Interval = TimeSpan.FromMilliseconds(16);
        idle = 0;
        hr = Show();
        if (Ccw.Calls && (hr < 0 || shown == 0)) Ccw.Log($"SwapChainPanel {Panel.Name}: frame {count}, {bitmap?.PixelWidth}x{bitmap?.PixelHeight}: {hr:x8}");
        shown = count;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SWAP_CHAIN_DESC1
    {
        public uint Width, Height, Format;
        public int Stereo;
        public uint SampleCount, SampleQuality, BufferUsage, BufferCount, Scaling, SwapEffect, AlphaMode, Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }
    [StructLayout(LayoutKind.Sequential)] struct MAPPED_SUBRESOURCE { public byte* Data; public uint RowPitch, DepthPitch; }
    [StructLayout(LayoutKind.Sequential)] struct MATRIX { public float M11, M12, M21, M22, M31, M32; }

    int Show()
    {
        var sv = *(IntPtr**)chain;
        SWAP_CHAIN_DESC1 desc;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, SWAP_CHAIN_DESC1*, int>)sv[18])(chain, &desc);
        if (hr < 0) return hr;
        if (desc.Format != 87 /* B8G8R8A8_UNORM */ && desc.Format != 28 /* R8G8B8A8_UNORM */)
        {
            refused = true;
            Ccw.Log($"SwapChainPanel: format {desc.Format} not supported");
            return unchecked((int)0x80004001);
        }
        MATRIX matrix;
        if (((delegate* unmanaged[Stdcall]<IntPtr, MATRIX*, int>)sv[35])(chain, &matrix) < 0) matrix = new MATRIX { M11 = 1, M22 = 1 };

        IntPtr texture = IntPtr.Zero, device = IntPtr.Zero, staging = IntPtr.Zero, context = IntPtr.Zero;
        int w = (int)desc.Width, h = (int)desc.Height;
        try
        {
            var iid = IID_ID3D11Texture2D;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)sv[9])(chain, desc.BufferCount - 1, &iid, &texture)) < 0) return hr;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)(*(IntPtr**)texture)[3])(texture, &device);
            var dv = *(IntPtr**)device;
            var copy = new TEXTURE2D_DESC
            {
                Width = desc.Width, Height = desc.Height, MipLevels = 1, ArraySize = 1, Format = desc.Format, SampleCount = 1,
                Usage = 3 /* staging */, CPUAccessFlags = 0x20000 /* read */,
            };
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, void*, IntPtr*, int>)dv[5])(device, &copy, null, &staging)) < 0) return hr;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)dv[40])(device, &context);
            var cv = *(IntPtr**)context;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)cv[47])(context, staging, texture);
            MAPPED_SUBRESOURCE mapped;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, MAPPED_SUBRESOURCE*, int>)cv[14])(context, staging, 0, 1 /* read */, 0, &mapped)) < 0)
                return hr;
            if (pixels.Length != w * h * 4) pixels = new byte[w * h * 4];
            bool opaque = desc.AlphaMode is 0 or 3 /* unspecified, ignore */, swap = desc.Format == 28;
            fixed (byte* dst = pixels)
                for (int y = 0; y < h; y++)
                {
                    byte* row = dst + (long)y * w * 4;
                    System.Buffer.MemoryCopy(mapped.Data + (long)mapped.RowPitch * y, row, w * 4, w * 4);
                    if (opaque) for (int x = 3; x < w * 4; x += 4) row[x] = 255;
                    if (swap) for (int x = 0; x < w * 4; x += 4) (row[x], row[x + 2]) = (row[x + 2], row[x]);
                }
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)cv[15])(context, staging, 0);
        }
        finally
        {
            if (context != IntPtr.Zero) Ccw.ComRelease(context);
            if (staging != IntPtr.Zero) Ccw.ComRelease(staging);
            if (device != IntPtr.Zero) Ccw.ComRelease(device);
            if (texture != IntPtr.Zero) Ccw.ComRelease(texture);
        }

        bool replaced = bitmap == null || bitmap.PixelWidth != w || bitmap.PixelHeight != h;
        if (replaced) bitmap = new Imaging.WriteableBitmap(w, h);
        using (var target = bitmap!.PixelBuffer.AsStream()) target.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        if (Panel.Background is not Media.ImageBrush brush || replaced)
            Panel.Background = brush = new Media.ImageBrush
            {
                ImageSource = bitmap, Stretch = Media.Stretch.None, AlignmentX = Media.AlignmentX.Left, AlignmentY = Media.AlignmentY.Top,
            };
        bool identity = matrix.M11 == 1 && matrix.M22 == 1 && matrix.M31 == 0 && matrix.M32 == 0;
        if (!identity || brush.RelativeTransform != null)
            brush.RelativeTransform = identity ? null : new Media.MatrixTransform
            {
                Matrix = new Media.Matrix(matrix.M11, 0, 0, matrix.M22, matrix.M31 / Math.Max(1, Panel.ActualWidth), matrix.M32 / Math.Max(1, Panel.ActualHeight)),
            };
        return 0;
    }
}
