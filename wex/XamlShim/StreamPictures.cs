// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// BitmapSource.SetSource and SetSourceAsync (so BitmapImage's and WriteableBitmap's as well): the picture in a stream of
// the application's, a native IRandomAccessStream. Its bytes are read through an IStream over it (shcore), which begins at
// the start wherever the stream stands, and Uno decodes a copy of them. The copy is made before SetSourceAsync returns, so the returned action has
// already completed. Before, SetSourceAsync was not implemented: Media Player gave up the title and the cover of a file.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Imaging = Microsoft.UI.Xaml.Media.Imaging;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Media_Imaging_BitmapSource
{
    const int E_INVALIDARG = unchecked((int)0x80070057), E_FAIL = unchecked((int)0x80004005);
    /* no picture an application shows is larger; a stream without an end stops here */
    const long MaxBytes = 512L << 20;
    static readonly Guid IID_IStream = new("0000000c-0000-0000-c000-000000000046");

    [DllImport("shcore.dll", ExactSpelling = true)]
    static extern int CreateStreamOverRandomAccessStream(IntPtr source, Guid* iid, IntPtr* stream);

    static readonly System.Reflection.MethodInfo invalidate =
        typeof(Microsoft.UI.Xaml.Media.ImageSource).GetMethod("InvalidateSource", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

    int IUI_Xaml_Media_Imaging_IBitmapSource_Abi.SetSource(IntPtr streamSource) => Load(streamSource);

    int IUI_Xaml_Media_Imaging_IBitmapSource_Abi.SetSourceAsync(IntPtr streamSource, IntPtr* result)
    {
        *result = IntPtr.Zero;
        int hr = Load(streamSource);
        if (hr >= 0) *result = Ccw.Get(new CompletedAction(), CompletedAction.IID_IAsyncAction);
        return hr;
    }

    /* before Uno takes a new picture, for a bitmap with a buffer (PixelBuffers.cs) */
    internal virtual void Loading(MemoryStream picture) { }

    int Load(IntPtr source)
    {
        if (source == IntPtr.Zero) return E_INVALIDARG;
        if (UnoObject is not Imaging.BitmapSource bitmap) return E_FAIL;
        int hr = Read(source, out var data);
        if (hr < 0)
        {
            Ccw.Log($"BitmapSource: the stream cannot be read: {hr:x8}");
            return hr;
        }
        try
        {
            Loading(data!);
            bitmap.SetSource(data!);
            /* one that is shown already, without a picture so far or with another: Uno opens a source again when it is told that it changed, and tells a
             * BitmapImage's not. The picture stayed empty, and an application that waits for ImageOpened waited on (the banner of the Store) */
            if (bitmap is Imaging.BitmapImage) invalidate.Invoke(bitmap, null);
            if (Ccw.Calls) Ccw.Log($"BitmapSource: {data!.Length} bytes, {bitmap.PixelWidth}x{bitmap.PixelHeight}");
            return 0;
        }
        catch (Exception e)
        {
            Ccw.Log($"BitmapSource.SetSource: {e.GetType().Name} {e.Message}");
            return e.HResult < 0 ? e.HResult : E_FAIL;
        }
    }

    /* all of a native stream */
    static int Read(IntPtr source, out MemoryStream? data)
    {
        IntPtr stream;
        Guid iid = IID_IStream;
        data = null;
        int hr = CreateStreamOverRandomAccessStream(source, &iid, &stream);
        if (hr < 0) return hr;
        try
        {
            var copy = new MemoryStream();
            var block = new byte[65536];
            /* ISequentialStream.Read */
            var read = (delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)(*(IntPtr**)stream)[3];
            while (true)
            {
                uint got = 0;
                fixed (byte* p = block) hr = read(stream, p, (uint)block.Length, &got);
                if (hr < 0) return hr;
                if (got == 0) break;
                if (copy.Length + got > MaxBytes) return E_INVALIDARG;
                copy.Write(block, 0, (int)got);
            }
            copy.Position = 0;
            data = copy;
            return 0;
        }
        finally { Ccw.ComRelease(stream); }
    }
}
