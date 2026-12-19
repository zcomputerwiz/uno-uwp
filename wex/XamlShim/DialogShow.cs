// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// ContentDialog.ShowAsync and ShowAsync(placement): Uno's dialog is shown, and the application gets a
// Windows.Foundation.IAsyncOperation<ContentDialogResult> that completes when the dialog closes, with its result.
// Before, ShowAsync was not implemented: no dialog of an application appeared.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Controls_ContentDialog
{
    int Show(Mux.Controls.ContentDialogPlacement? placement, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (UnoObject is not Mux.Controls.ContentDialog dialog) return unchecked((int)0x80004005);
        try
        {
            /* a UWP application never sets it (its dialogs belong to the window); Uno's dialog needs it */
            if (dialog.XamlRoot == null && UI_Xaml_Window.Activated?.Content?.XamlRoot is { } root) dialog.XamlRoot = root;
            var shown = placement is { } p ? dialog.ShowAsync(p) : dialog.ShowAsync();
            var operation = new DialogOperation(dialog, shown);
            *result = Ccw.Get(operation, DialogOperation.Iid);
            return 0;
        }
        catch (Exception e)
        {
            Ccw.Log($"ContentDialog.ShowAsync failed: {e.GetType().Name} {e.Message}");
            /* Windows: another dialog is open already */
            return unchecked((int)0x80000019);
        }
    }

    int IUI_Xaml_Controls_IContentDialog_Abi.ShowAsync(IntPtr* result) => Show(null, result);

    int IUI_Xaml_Controls_IContentDialog3_Abi.ShowAsyncWithPlacement(int placement, IntPtr* result) =>
        Show((Mux.Controls.ContentDialogPlacement)placement, result);
}

/* Windows.Foundation.IAsyncOperation<ContentDialogResult>: started until the dialog closes; the handler set runs then */
sealed unsafe class DialogOperation : ShimObject
{
    public static readonly Guid Iid = PInterface.Iid("pinterface({9fc2b0bb-e446-44e2-aa61-9cab8f636af2};enum(Windows.UI.Xaml.Controls.ContentDialogResult;i4))");
    static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    const int Started = 0, Completed = 1, Canceled = 2, Error = 3, E_ILLEGAL_DELEGATE_ASSIGNMENT = unchecked((int)0x80000018);
    static uint ids;

    readonly uint id = Interlocked.Increment(ref ids);
    readonly Windows.Foundation.IAsyncOperation<Mux.Controls.ContentDialogResult> uno;
    readonly SynchronizationContext? context = SynchronizationContext.Current;
    int status = Started, code, answer;
    IntPtr handler;
    bool told;

    public override string RuntimeClassName => "Windows.Foundation.IAsyncOperation`1<Windows.UI.Xaml.Controls.ContentDialogResult>";

    static readonly (Guid, IntPtr, Func<object, bool>)[] table = [(Iid, MakeOperation(), _ => true), (IID_IAsyncInfo, MakeInfo(), _ => true)];
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    public DialogOperation(Mux.Controls.ContentDialog dialog, Windows.Foundation.IAsyncOperation<Mux.Controls.ContentDialogResult> shown)
    {
        uno = shown;
        /* the result from Closed: Uno's GetResults, called from its own Completed, blocks the dispatcher */
        void Closed(Mux.Controls.ContentDialog sender, Mux.Controls.ContentDialogClosedEventArgs e) { dialog.Closed -= Closed; answer = (int)e.Result; }
        dialog.Closed += Closed;
        /* the operation lives until the dialog closes and its handler has run (released in Tell) */
        Ccw.Get(this, Iid);
        shown.Completed = (operation, state) =>
        {
            Ccw.Log($"ContentDialog closed: {state}");
            status = state switch
            {
                Windows.Foundation.AsyncStatus.Completed => Completed,
                Windows.Foundation.AsyncStatus.Canceled => Canceled,
                _ => Error,
            };
            if (status == Error)
            {
                code = operation.ErrorCode?.HResult ?? unchecked((int)0x80004005);
                Ccw.Log($"ContentDialog.ShowAsync ended with an error: {operation.ErrorCode?.GetType().Name} {operation.ErrorCode?.Message}");
            }
            Tell();
        };
    }

    /* the application's handler, once there are both a handler and an end; on the dispatcher as Windows does */
    void Tell()
    {
        IntPtr h;
        lock (this)
        {
            if (told || handler == IntPtr.Zero || status == Started) return;
            told = true;
            h = handler;
        }
        var self = Ccw.Get(this, Iid);
        void Run()
        {
            try { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int>)(*(IntPtr**)h)[3])(h, self, status); }
            catch (Exception e) { Ccw.Log($"dialog completed handler: {e}"); }
            finally { Ccw.ComRelease(self); Ccw.ComRelease(self); }
        }
        if (context != null) context.Post(_ => Run(), null);
        else Run();
    }

    static DialogOperation Self(IntPtr block) => (DialogOperation)Ccw.Target(block);

    static IntPtr MakeOperation()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(DialogOperation), sizeof(IntPtr) * 9);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&PutCompleted;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetCompleted;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetResults;
        return (IntPtr)v;
    }

    static IntPtr MakeInfo()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(DialogOperation), sizeof(IntPtr) * 11);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetId;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetStatus;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetErrorCode;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Cancel;
        v[10] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Close;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int PutCompleted(IntPtr block, IntPtr value)
    {
        var self = Self(block);
        lock (self)
        {
            if (self.handler != IntPtr.Zero) return E_ILLEGAL_DELEGATE_ASSIGNMENT;
            if (value == IntPtr.Zero) return 0;
            Ccw.ComAddRef(value);
            self.handler = value;
        }
        self.Tell();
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
    static int GetResults(IntPtr block, int* value)
    {
        var self = Self(block);
        *value = self.answer;
        return self.status switch { Completed => 0, Started => unchecked((int)0x8000000E), Canceled => unchecked((int)0x800704C7), _ => self.code };
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetId(IntPtr block, uint* id) { *id = Self(block).id; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetStatus(IntPtr block, int* status) { *status = Self(block).status; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetErrorCode(IntPtr block, int* code) { *code = Self(block).status == Error ? Self(block).code : 0; return 0; }
    /* Windows hides the dialog; its result is None then */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Cancel(IntPtr block)
    {
        try { Self(block).uno.Cancel(); } catch (Exception e) { Ccw.Log($"dialog cancel: {e.Message}"); }
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Close(IntPtr block) => 0;
}
