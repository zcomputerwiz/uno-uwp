// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// FocusManager.TryFocusAsync and TryMoveFocusAsync: Uno moves the focus before they return, as Windows does for elements
// of the same process, so the operation the application gets has already completed (the Calculator focuses the text box
// of a new equation this way).
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Input_FocusManager_Factory
{
    const int E_INVALIDARG = unchecked((int)0x80070057);

    static int Return(Windows.Foundation.IAsyncOperation<Mux.Input.FocusMovementResult> operation, IntPtr* result)
    {
        bool succeeded = operation.Status == Windows.Foundation.AsyncStatus.Completed && operation.GetResults().Succeeded;
        *result = Ccw.Get(new FocusOperation(succeeded), FocusOperation.Iid);
        return 0;
    }

    int IUI_Xaml_Input_IFocusManagerStatics5_Abi.TryFocusAsync(IntPtr element, int value, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(element) is not Mux.DependencyObject target || !Enum.IsDefined((Mux.FocusState)value)) return E_INVALIDARG;
        return Return(Mux.Input.FocusManager.TryFocusAsync(target, (Mux.FocusState)value), result);
    }

    int IUI_Xaml_Input_IFocusManagerStatics5_Abi.TryMoveFocusAsync(int direction, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (!Enum.IsDefined((Mux.Input.FocusNavigationDirection)direction)) return E_INVALIDARG;
        return Return(Mux.Input.FocusManager.TryMoveFocusAsync((Mux.Input.FocusNavigationDirection)direction), result);
    }
}

/* Windows.UI.Xaml.Input.FocusMovementResult */
sealed unsafe class FocusResult(bool succeeded) : ShimObject
{
    public static readonly Guid Iid = new("06dfead3-c2ae-44bb-bfab-9c73de8407a4");
    readonly bool succeeded = succeeded;

    public override string RuntimeClassName => "Windows.UI.Xaml.Input.FocusMovementResult";

    static readonly (Guid, IntPtr, Func<object, bool>)[] table = [(Iid, Make(), _ => true)];
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static IntPtr Make()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(FocusResult), sizeof(IntPtr) * 7);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&GetSucceeded;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetSucceeded(IntPtr block, byte* value) { *value = (byte)(((FocusResult)Ccw.Target(block)).succeeded ? 1 : 0); return 0; }
}

/* a completed Windows.Foundation.IAsyncOperation<FocusMovementResult>: a handler runs when it is set */
sealed unsafe class FocusOperation(bool succeeded) : ShimObject
{
    public static readonly Guid Iid = new("0ea4496b-37de-5e58-8b0d-2c3990c4cbb2");
    static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    const int Completed = 1, E_ILLEGAL_DELEGATE_ASSIGNMENT = unchecked((int)0x80000018);
    static uint ids;

    readonly uint id = Interlocked.Increment(ref ids);
    readonly FocusResult result = new(succeeded);
    IntPtr handler;

    public override string RuntimeClassName => "Windows.Foundation.IAsyncOperation`1<Windows.UI.Xaml.Input.FocusMovementResult>";

    static readonly (Guid, IntPtr, Func<object, bool>)[] table = [(Iid, MakeOperation(), _ => true), (IID_IAsyncInfo, MakeInfo(), _ => true)];
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static FocusOperation Self(IntPtr block) => (FocusOperation)Ccw.Target(block);

    static IntPtr MakeOperation()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(FocusOperation), sizeof(IntPtr) * 9);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&PutCompleted;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetCompleted;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetResults;
        return (IntPtr)v;
    }

    static IntPtr MakeInfo()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(FocusOperation), sizeof(IntPtr) * 11);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetId;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetStatus;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetErrorCode;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Nothing;
        v[10] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Nothing;
        return (IntPtr)v;
    }

    /* AsyncOperationCompletedHandler.Invoke(asyncInfo, status), from the dispatcher as CompletedAction does */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int PutCompleted(IntPtr block, IntPtr value)
    {
        var self = Self(block);
        if (self.handler != IntPtr.Zero) return E_ILLEGAL_DELEGATE_ASSIGNMENT;
        if (value == IntPtr.Zero) return 0;
        Ccw.ComAddRef(value);
        self.handler = value;
        var operation = Ccw.Get(self, Iid);
        void Run()
        {
            try { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int>)(*(IntPtr**)value)[3])(value, operation, Completed); }
            catch (Exception e) { Ccw.Log($"focus completed handler: {e}"); }
            finally { Ccw.ComRelease(operation); }
        }
        if (SynchronizationContext.Current is { } context) context.Post(_ => Run(), null);
        else Run();
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCompleted(IntPtr block, IntPtr* value)
    {
        var h = Self(block).handler;
        if (h != IntPtr.Zero) Ccw.ComAddRef(h);
        *value = h;
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetResults(IntPtr block, IntPtr* value) { *value = Ccw.Get(Self(block).result, FocusResult.Iid); return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetId(IntPtr block, uint* id) { *id = Self(block).id; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetStatus(IntPtr block, int* status) { *status = Completed; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetErrorCode(IntPtr block, int* code) { *code = 0; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Nothing(IntPtr block) => 0;
}
