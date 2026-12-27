// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// WriteableBitmap.PixelBuffer: a Windows.Storage.Streams.IBuffer whose bytes an application reaches through IBufferByteAccess (C#'s AsStream and
// AsBuffer do) to read a decoded picture or to draw one itself. Uno's buffer is a .NET object. The one here has native memory: the bitmap's pixels
// are copied into it when it is first asked for and after a new source, and back when the application calls Invalidate, which shows them.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Imaging = Microsoft.UI.Xaml.Media.Imaging;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Media_Imaging_WriteableBitmap
{
    PixelBuffer? pixels;
    bool stale;

    Imaging.WriteableBitmap Bitmap => (Imaging.WriteableBitmap)UnoObject!;

    /* Uno sizes the buffer before it reads the size of the new picture, and has no room for a larger one */
    internal override void Loading(MemoryStream picture)
    {
        var size = new Imaging.BitmapImage();
        size.SetSource(picture);
        picture.Position = 0;
        if (size.PixelWidth > 0 && size.PixelHeight > 0 && (size.PixelWidth, size.PixelHeight) != (Bitmap.PixelWidth, Bitmap.PixelHeight))
            UI_Xaml_Media_Imaging_SoftwareBitmapSource.Resize(Bitmap, size.PixelWidth, size.PixelHeight);
        stale = true;
    }

    int IUI_Xaml_Media_Imaging_IWriteableBitmap_Abi.get_PixelBuffer(IntPtr* result)
    {
        var source = Bitmap.PixelBuffer;
        if (pixels == null || pixels.Capacity != source.Capacity) (pixels, stale) = (new PixelBuffer(source.Capacity), true);
        if (stale)
        {
            using var from = source.AsStream();
            from.ReadExactly(pixels.Span);
            stale = false;
        }
        *result = Ccw.Get(pixels, PixelBuffer.IID_IBuffer);
        return 0;
    }

    int IUI_Xaml_Media_Imaging_IWriteableBitmap_Abi.Invalidate()
    {
        var target = Bitmap.PixelBuffer;
        if (pixels != null && !stale && pixels.Capacity == target.Capacity)
        {
            using var to = target.AsStream();
            to.Write(pixels.Span);
        }
        Bitmap.Invalidate();
        return 0;
    }
}

/* Windows.Storage.Streams.IBuffer and IBufferByteAccess over native memory of a fixed size */
sealed unsafe class PixelBuffer : ShimObject
{
    public static readonly Guid IID_IBuffer = new("905a0fe0-bc53-11df-8c49-001e4fc686da");
    static readonly Guid IID_IBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    const int E_INVALIDARG = unchecked((int)0x80070057);

    readonly byte* data;
    internal readonly uint Capacity;
    uint length;

    internal PixelBuffer(uint capacity)
    {
        data = (byte*)NativeMemory.AllocZeroed(Math.Max(capacity, 1));
        Capacity = length = capacity;
        GC.AddMemoryPressure(Math.Max(capacity, 1));
    }

    ~PixelBuffer()
    {
        NativeMemory.Free(data);
        GC.RemoveMemoryPressure(Math.Max(Capacity, 1));
    }

    internal Span<byte> Span => new(data, (int)Capacity);

    public override string RuntimeClassName => "Windows.Storage.Streams.Buffer";
    static readonly (Guid, IntPtr, Func<object, bool>)[] table = [(IID_IBuffer, MakeBuffer(), _ => true), (IID_IBufferByteAccess, MakeAccess(), _ => true)];
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static IntPtr MakeBuffer()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(PixelBuffer), sizeof(IntPtr) * 9);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetCapacity;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetLength;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, int>)&PutLength;
        return (IntPtr)v;
    }

    static IntPtr MakeAccess()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(PixelBuffer), sizeof(IntPtr) * 4);
        var inspectable = stackalloc IntPtr[6];
        Ccw.FillInspectable(inspectable);
        (v[0], v[1], v[2]) = (inspectable[0], inspectable[1], inspectable[2]);
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte**, int>)&GetBytes;
        return (IntPtr)v;
    }

    static PixelBuffer Self(IntPtr block) => (PixelBuffer)Ccw.Target(block);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCapacity(IntPtr block, uint* value) { *value = Self(block).Capacity; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetLength(IntPtr block, uint* value) { *value = Self(block).length; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int PutLength(IntPtr block, uint value)
    {
        var self = Self(block);
        if (value > self.Capacity) return E_INVALIDARG;
        self.length = value;
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetBytes(IntPtr block, byte** value) { *value = Self(block).data; return 0; }
}
