// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Media.Imaging.SoftwareBitmapSource over Uno's WriteableBitmap (Uno has no Skia SoftwareBitmapSource).
// SetBitmapAsync reads the pixels of the application's SoftwareBitmap (Wine's windows.graphics, a native object)
// through IBitmapBuffer and IMemoryBufferByteAccess. Like Windows, it takes Bgra8 with premultiplied alpha or no alpha
// only; the pixels go to the WriteableBitmap's buffer as they are (premultiplied BGRA, Uno's surface format), alpha 255
// for Ignore. The copy is made before SetBitmapAsync returns, so the returned action has already completed.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage.Streams;
using Imaging = Microsoft.UI.Xaml.Media.Imaging;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Media_Imaging_SoftwareBitmapSource
{
    const int E_INVALIDARG = unchecked((int)0x80070057);
    const int Bgra8 = 87, Premultiplied = 0, Ignore = 2;

    static readonly Guid IID_ISoftwareBitmap = new("689e0708-7eef-483f-963f-da938818e073");
    static readonly Guid IID_IMemoryBuffer = new("fbc4dd2a-245b-11e4-af98-689423260cf8");
    static readonly Guid IID_IMemoryBufferByteAccess = new("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");
    static readonly Guid IID_IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    Imaging.WriteableBitmap Bitmap => (Imaging.WriteableBitmap)UnoObject!;

    int IUI_Xaml_Media_Imaging_ISoftwareBitmapSource_Abi.SetBitmapAsync(IntPtr softwareBitmap, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (softwareBitmap == IntPtr.Zero)
            Show(1, 1, null);
        else
        {
            int hr = Read(softwareBitmap, out int width, out int height, out byte[]? pixels);
            if (hr < 0) return hr;
            Show(width, height, pixels);
        }
        *result = Ccw.Get(new CompletedAction(), CompletedAction.IID_IAsyncAction);
        return 0;
    }

    /* Close: the source shows nothing again */
    int IFoundation_IClosable_Abi.Close()
    {
        Show(1, 1, null);
        return 0;
    }

    void Show(int width, int height, byte[]? pixels)
    {
        var bitmap = Bitmap;
        if (bitmap.PixelWidth != width || bitmap.PixelHeight != height) Resize(bitmap, width, height);
        using (var target = bitmap.PixelBuffer.AsStream())
        {
            pixels ??= new byte[width * height * 4];
            target.Write(pixels, 0, (int)Math.Min(pixels.Length, target.Length));
        }
        bitmap.Invalidate();
        if (Ccw.Calls) Ccw.Log($"SoftwareBitmapSource: shows {width}x{height} (bitmap now {bitmap.PixelWidth}x{bitmap.PixelHeight})");
        if (Environment.GetEnvironmentVariable("XAMLSHIM_SBSDUMP") is { Length: > 0 } path && pixels != null)
            DumpBmp(path, width, height, pixels);
    }

    /* diagnostics: the pixels as a 32-bit top-down BMP (the bytes as given, premultiplied BGRA) */
    static void DumpBmp(string path, int width, int height, byte[] pixels)
    {
        try
        {
            using var f = new System.IO.BinaryWriter(System.IO.File.Create(path));
            f.Write((ushort)0x4d42); f.Write(54 + pixels.Length); f.Write(0); f.Write(54);
            f.Write(40); f.Write(width); f.Write(-height); f.Write((ushort)1); f.Write((ushort)32);
            f.Write(0); f.Write(pixels.Length); f.Write(2835); f.Write(2835); f.Write(0); f.Write(0);
            f.Write(pixels);
            Ccw.Log($"SoftwareBitmapSource: frame written to {path}");
        }
        catch (Exception e) { Ccw.Log($"SoftwareBitmapSource: frame not written: {e.Message}"); }
    }

    /* a new size for the WriteableBitmap: its pixel size (internal setters) and a buffer of that size (UpdateBuffer).
     * SetSource with an encoded image of the size is not used: Uno sizes the buffer before it reads the new size from
     * the image, and the decoder then writes past the end of the old buffer. */
    internal static void Resize(Imaging.WriteableBitmap bitmap, int width, int height)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var source = typeof(Imaging.BitmapSource);
        var update = typeof(Imaging.WriteableBitmap).GetMethod("UpdateBuffer", any);
        if (source.GetProperty("PixelWidth", any) is not { } w || source.GetProperty("PixelHeight", any) is not { } h || update == null)
            throw new MissingMemberException("WriteableBitmap: no way to set the pixel size");
        w.SetValue(bitmap, width);
        h.SetValue(bitmap, height);
        update.Invoke(bitmap, null);
    }

    /* the pixels of a native ISoftwareBitmap, rows packed (width * 4 bytes) */
    static int Read(IntPtr unknown, out int width, out int height, out byte[]? pixels)
    {
        width = height = 0;
        pixels = null;
        int hr = Ccw.QueryInterface(unknown, IID_ISoftwareBitmap, out IntPtr bitmap);
        if (hr < 0) return E_INVALIDARG;
        IntPtr buffer = IntPtr.Zero, memory = IntPtr.Zero, reference = IntPtr.Zero, access = IntPtr.Zero;
        try
        {
            var v = *(IntPtr**)bitmap;
            int format, alpha, w, h;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)v[6])(bitmap, &format)) < 0) return hr;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)v[7])(bitmap, &alpha)) < 0) return hr;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)v[8])(bitmap, &w)) < 0) return hr;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)v[9])(bitmap, &h)) < 0) return hr;
            if (format != Bgra8 || (alpha != Premultiplied && alpha != Ignore) || w <= 0 || h <= 0)
            {
                Ccw.Log($"SoftwareBitmapSource.SetBitmapAsync: format {format}, alpha {alpha}, {w}x{h} not supported");
                return E_INVALIDARG;
            }

            /* LockBuffer(Read), the plane's layout, then the bytes */
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)v[15])(bitmap, 0, &buffer)) < 0) return hr;
            BitmapPlaneDescription plane;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, BitmapPlaneDescription*, int>)(*(IntPtr**)buffer)[7])(buffer, 0, &plane)) < 0) return hr;
            if ((hr = Ccw.QueryInterface(buffer, IID_IMemoryBuffer, out memory)) < 0) return hr;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)memory)[6])(memory, &reference)) < 0) return hr;
            if ((hr = Ccw.QueryInterface(reference, IID_IMemoryBufferByteAccess, out access)) < 0) return hr;
            byte* data;
            uint capacity;
            if ((hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, int>)(*(IntPtr**)access)[3])(access, &data, &capacity)) < 0) return hr;

            int row = w * 4;
            if (plane.StartIndex < 0 || plane.Stride < row || (long)plane.StartIndex + (long)plane.Stride * (h - 1) + row > capacity)
                return E_INVALIDARG;
            var copy = new byte[row * h];
            fixed (byte* dst = copy)
            {
                for (int y = 0; y < h; y++)
                    System.Buffer.MemoryCopy(data + plane.StartIndex + (long)plane.Stride * y, dst + (long)row * y, row, row);
                if (alpha == Ignore)
                    for (int i = 3; i < copy.Length; i += 4) dst[i] = 255;
            }
            width = w;
            height = h;
            pixels = copy;
            return 0;
        }
        finally
        {
            if (access != IntPtr.Zero) Ccw.ComRelease(access);
            if (reference != IntPtr.Zero) { Close(reference); Ccw.ComRelease(reference); }
            if (memory != IntPtr.Zero) Ccw.ComRelease(memory);
            if (buffer != IntPtr.Zero) { Close(buffer); Ccw.ComRelease(buffer); }
            Ccw.ComRelease(bitmap);
        }
    }

    /* IClosable.Close of a native object, so the bitmap's buffer lock ends now */
    static void Close(IntPtr p)
    {
        if (Ccw.QueryInterface(p, IID_IClosable, out IntPtr closable) < 0) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr**)closable)[6])(closable);
        Ccw.ComRelease(closable);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapPlaneDescription { public int StartIndex, Width, Height, Stride; }
}

public unsafe partial class UI_Xaml_Media_Imaging_SoftwareBitmapSource_Factory
{
    /* an empty source: a 1x1 transparent WriteableBitmap until SetBitmapAsync */
    public override int ActivateInstance(IntPtr* result)
    {
        var bitmap = new Imaging.WriteableBitmap(1, 1);
        var shim = Ccw.Wrap(bitmap, () => new UI_Xaml_Media_Imaging_SoftwareBitmapSource { UnoObject = bitmap });
        *result = Ccw.GetDefault(shim);
        return 0;
    }
}

/* Windows.Foundation.IAsyncAction of a task; without one it has already completed. A Completed handler that is set after the end runs then. */
sealed unsafe class CompletedAction(Task? task = null, Action? cancel = null) : ShimObject
{
    public static readonly Guid IID_IAsyncAction = new("5a648006-843a-4da9-865b-9d26e5dfad7b");
    static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    const int Started = 0, Completed = 1, Canceled = 2, Error = 3;
    const int E_ILLEGAL_DELEGATE_ASSIGNMENT = unchecked((int)0x80000018), E_ILLEGAL_METHOD_CALL = unchecked((int)0x8000000E), ERROR_CANCELLED = unchecked((int)0x800704C7);
    static uint ids;

    readonly uint id = Interlocked.Increment(ref ids);
    IntPtr handler;

    int Status => task switch
    {
        null or { IsCompletedSuccessfully: true } => Completed,
        { IsCanceled: true } => Canceled,
        { IsFaulted: true } => Error,
        _ => Started,
    };
    int Code => task?.Exception?.InnerException?.HResult ?? 0;

    public override string RuntimeClassName => "Windows.Foundation.IAsyncAction";

    static readonly (Guid, IntPtr, Func<object, bool>)[] table =
        [(IID_IAsyncAction, MakeAction(), _ => true), (IID_IAsyncInfo, MakeInfo(), _ => true)];
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static CompletedAction Self(IntPtr block) => (CompletedAction)Ccw.Target(block);

    static IntPtr MakeAction()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(CompletedAction), sizeof(IntPtr) * 9);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&PutCompleted;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetCompleted;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&GetResults;
        return (IntPtr)v;
    }

    static IntPtr MakeInfo()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(CompletedAction), sizeof(IntPtr) * 11);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetId;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetStatus;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetErrorCode;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Cancel;
        v[10] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Nothing;
        return (IntPtr)v;
    }

    /* AsyncActionCompletedHandler.Invoke(asyncInfo, status) */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int PutCompleted(IntPtr block, IntPtr value)
    {
        var self = Self(block);
        if (self.handler != IntPtr.Zero) return E_ILLEGAL_DELEGATE_ASSIGNMENT;
        if (value == IntPtr.Zero) return 0;
        Ccw.ComAddRef(value);
        self.handler = value;
        /* the handler resumes the application's coroutine: it runs from the dispatcher, not inside this call, so that the
         * application's own code (and its C++ exceptions) never runs under a managed frame */
        var action = Ccw.Get(self, IID_IAsyncAction);
        void Run()
        {
            try { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int>)(*(IntPtr**)value)[3])(value, action, self.Status); }
            catch (Exception e) { Ccw.Log($"IAsyncAction completed handler: {e}"); }
            finally { Ccw.ComRelease(action); }
        }
        var context = SynchronizationContext.Current;
        void Tell() { if (context != null) context.Post(_ => Run(), null); else Run(); }
        if (self.Status != Started) Tell();
        else self.Whole!.ContinueWith(_ => Tell(), TaskScheduler.Default);
        return 0;
    }
    Task? Whole => task;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCompleted(IntPtr block, IntPtr* value)
    {
        var h = Self(block).handler;
        if (h != IntPtr.Zero) Ccw.ComAddRef(h);
        *value = h;
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetResults(IntPtr block)
    {
        var self = Self(block);
        return self.Status switch { Completed => 0, Canceled => ERROR_CANCELLED, Error => self.Code, _ => E_ILLEGAL_METHOD_CALL };
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetId(IntPtr block, uint* id) { *id = Self(block).id; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetStatus(IntPtr block, int* status) { *status = Self(block).Status; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetErrorCode(IntPtr block, int* code) { *code = Self(block).Code; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Cancel(IntPtr block) { if (Self(block) is { Status: Started } self) self.Stop(); return 0; }
    void Stop() { try { cancel?.Invoke(); } catch (Exception e) { Ccw.Log($"IAsyncAction.Cancel: {e.Message}"); } }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Nothing(IntPtr block) => 0;
}
