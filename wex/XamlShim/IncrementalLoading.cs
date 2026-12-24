// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// ISupportIncrementalLoading of an application's list: a ListView or GridView asks it for more items when it comes near the end of
// those there are, and for the first ones when it is empty. Uno's lists do so for a source that has the interface; the application's lists
// are NativeList here, which passes it on. (Media Player's home page has nothing to show, and says nothing of it, until it is asked.)
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public sealed unsafe partial class NativeList : Mux.Data.ISupportIncrementalLoading
{
    static readonly Guid IID_ISupportIncrementalLoading = new("7f5ee992-7694-4e6c-a51b-e34bf43de743");
    static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    const string resultSignature = "struct(Windows.UI.Xaml.Data.LoadMoreItemsResult;u4)";
    static readonly Guid IID_CompletedHandler = PInterface.Iid("pinterface({fcdcf02c-e5d8-4478-915a-4d90b74b83a5};" + resultSignature + ")");

    bool? incremental;

    /* the interface (AddRef'd), or zero for a list that has all its items */
    IntPtr Incremental()
    {
        if (incremental == false) return IntPtr.Zero;
        var has = Ccw.QueryInterface(Pointer, IID_ISupportIncrementalLoading, out var p) >= 0;
        if (incremental == null && has) Ccw.Log("a list with incremental loading");
        incremental = has;
        return has ? p : IntPtr.Zero;
    }

    public bool HasMoreItems
    {
        get
        {
            var p = Incremental();
            if (p == IntPtr.Zero) return false;
            byte more = 0;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)p)[7])(p, &more);
            Ccw.ComRelease(p);
            if (hr < 0) Ccw.Log($"HasMoreItems: {hr:x8}");
            return hr >= 0 && more != 0;
        }
    }

    public Windows.Foundation.IAsyncOperation<Mux.Data.LoadMoreItemsResult> LoadMoreItemsAsync(uint count) => Load(count).AsAsyncOperation();

    Task<Mux.Data.LoadMoreItemsResult> Load(uint count)
    {
        var p = Incremental();
        if (p == IntPtr.Zero) return Task.FromResult(default(Mux.Data.LoadMoreItemsResult));
        IntPtr operation = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)p)[6])(p, count, &operation);
        Ccw.ComRelease(p);
        if (Ccw.Calls) Ccw.Log($"LoadMoreItemsAsync({count}): {hr:x8}");
        Marshal.ThrowExceptionForHR(hr);
        if (operation == IntPtr.Zero) return Task.FromResult(default(Mux.Data.LoadMoreItemsResult));

        /* the operation ends on any thread; Uno's await comes back to the list's */
        var done = new TaskCompletionSource<Mux.Data.LoadMoreItemsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        /* AsyncOperationCompletedHandler.Invoke(operation, status): the status is an enumeration in the place of the second pointer */
        var handler = Ccw.Get(new NativeDelegate(IID_CompletedHandler, (ended, status) => Finish(ended, unchecked((int)(long)status), done)), IID_CompletedHandler);
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)operation)[6])(operation, handler);
        Ccw.ComRelease(handler);
        Ccw.ComRelease(operation);     /* it lives until it has ended */
        if (hr < 0) done.TrySetException(Marshal.GetExceptionForHR(hr)!);
        return done.Task;
    }

    static void Finish(IntPtr operation, int status, TaskCompletionSource<Mux.Data.LoadMoreItemsResult> done)
    {
        try
        {
            uint loaded = 0;
            if (status == 1)            /* Completed */
            {
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)operation)[8])(operation, &loaded);
                if (Ccw.Calls) Ccw.Log($"LoadMoreItemsAsync ended: {hr:x8}, {loaded} items");
                Marshal.ThrowExceptionForHR(hr);
                done.TrySetResult(new Mux.Data.LoadMoreItemsResult { Count = loaded });
                return;
            }
            int error = 0;
            if (status == 3 && Ccw.QueryInterface(operation, IID_IAsyncInfo, out var info) >= 0)      /* Error; get_ErrorCode is IAsyncInfo's third method */
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)info)[8])(info, &error);
                Ccw.ComRelease(info);
            }
            Ccw.Log($"LoadMoreItemsAsync ended with status {status}, {error:x8}");
            if (error < 0) done.TrySetException(Marshal.GetExceptionForHR(error)!);
            else done.TrySetResult(default);
        }
        catch (Exception e) { done.TrySetException(e); }
    }
}
