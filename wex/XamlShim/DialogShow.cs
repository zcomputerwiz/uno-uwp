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
    const int E_ASYNC_OPERATION_NOT_STARTED = unchecked((int)0x80000019);

    int Show(Mux.Controls.ContentDialogPlacement? placement, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (UnoObject is not Mux.Controls.ContentDialog dialog) return unchecked((int)0x80004005);
        /* Windows: one dialog open on a thread; another ShowAsync, of this dialog or another, fails */
        if (DialogOperation.Open != null)
        {
            Ccw.Log("ContentDialog.ShowAsync: a dialog is open already");
            return E_ASYNC_OPERATION_NOT_STARTED;
        }
        try
        {
            /* a UWP application never sets it (its dialogs belong to the thread's window); Uno's dialog needs it */
            if (dialog.XamlRoot == null && UI_Xaml_Window.Current?.Content?.XamlRoot is { } root) dialog.XamlRoot = root;
            var shown = placement is { } p ? dialog.ShowAsync(p) : dialog.ShowAsync();
            var operation = new DialogOperation(dialog, shown);
            *result = Ccw.Get(operation, DialogOperation.Iid);
            return 0;
        }
        catch (Exception e)
        {
            Ccw.Log($"ContentDialog.ShowAsync failed: {e.GetType().Name} {e.Message}");
            return E_ASYNC_OPERATION_NOT_STARTED;
        }
    }

    int IUI_Xaml_Controls_IContentDialog_Abi.ShowAsync(IntPtr* result) => Show(null, result);

    int IUI_Xaml_Controls_IContentDialog3_Abi.ShowAsyncWithPlacement(int placement, IntPtr* result) =>
        Show((Mux.Controls.ContentDialogPlacement)placement, result);
}

/* Windows.Foundation.IAsyncOperation<ContentDialogResult>: started until the dialog closes. It ends with the dialog's
   Closed (its result; Uno's GetResults, called from its own Completed, blocks the dispatcher), or with Uno's Completed
   when that is Canceled or an error. The application's handler runs on the dispatcher, never inside Uno's events:
   a dialog shown from it would meet Uno's dialog half closed. */
sealed unsafe class DialogOperation : ShimObject
{
    public static readonly Guid Iid = PInterface.Iid("pinterface({9fc2b0bb-e446-44e2-aa61-9cab8f636af2};enum(Windows.UI.Xaml.Controls.ContentDialogResult;i4))");
    static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    const int Started = 0, Completed = 1, Canceled = 2, Error = 3;
    const int E_ILLEGAL_DELEGATE_ASSIGNMENT = unchecked((int)0x80000018), E_ILLEGAL_STATE_CHANGE = unchecked((int)0x8000000D);
    static uint ids;

    /* the dialog open on this thread */
    [ThreadStatic] internal static Mux.Controls.ContentDialog? Open;
    /* the dialog whose operation is being canceled: Windows closes it without Closing (probe dialogcancel), Uno's cancel
       goes through Hide, which raises it; Events holds it back from the application, so that its handler cannot keep it */
    [ThreadStatic] internal static Mux.Controls.ContentDialog? Canceling;

    readonly uint id = Interlocked.Increment(ref ids);
    /* let go when the operation ends: a CCW block is never freed, and would keep every dialog shown and its content */
    Mux.Controls.ContentDialog? dialog;
    Windows.Foundation.IAsyncOperation<Mux.Controls.ContentDialogResult>? uno;
    readonly SynchronizationContext? context = SynchronizationContext.Current;
    readonly Microsoft.UI.Dispatching.DispatcherQueue? queue;
    int status = Started, code, answer;
    IntPtr handler;
    bool assigned, told, canceling, keep = true;

    public override string RuntimeClassName => "Windows.Foundation.IAsyncOperation`1<Windows.UI.Xaml.Controls.ContentDialogResult>";

    static readonly (Guid, IntPtr, Func<object, bool>)[] table = [(Iid, MakeOperation(), _ => true), (IID_IAsyncInfo, MakeInfo(), _ => true)];
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    public DialogOperation(Mux.Controls.ContentDialog dialog, Windows.Foundation.IAsyncOperation<Mux.Controls.ContentDialogResult> shown)
    {
        this.dialog = dialog;
        uno = shown;
        queue = dialog.DispatcherQueue;
        /* open until it really closes: a canceled operation ends before Closing, whose handler may keep it open */
        Open = dialog;
        void Shut(Mux.Controls.ContentDialog sender, Mux.Controls.ContentDialogClosedEventArgs e)
        {
            sender.Closed -= Shut;
            if (Open == sender) Open = null;
            if (Canceling == sender) Canceling = null;
        }
        dialog.Closed += Shut;
        /* the operation lives until the dialog ends and the application's handler, if any, has run */
        Ccw.Get(this, Iid);
        dialog.Closed += Closed;
        shown.Completed = (operation, state) =>
        {
            if (state == Windows.Foundation.AsyncStatus.Canceled) End(Canceled, 0, 0);
            else if (state == Windows.Foundation.AsyncStatus.Error)
            {
                Ccw.Log($"ContentDialog.ShowAsync ended with an error: {operation.ErrorCode?.GetType().Name} {operation.ErrorCode?.Message}");
                End(Error, 0, operation.ErrorCode?.HResult ?? unchecked((int)0x80004005));
            }
            /* Completed: told by Closed already, with the result; else (no Closed) the result None */
            else End(Completed, 0, 0);
        };
    }

    void Closed(Mux.Controls.ContentDialog sender, Mux.Controls.ContentDialogClosedEventArgs e) =>
        End(canceling ? Canceled : Completed, (int)e.Result, 0);

    /* the dialog's end, once: the result, no more dialog open, the application told */
    void End(int how, int result, int error)
    {
        bool release;
        Mux.Controls.ContentDialog? shown;
        lock (this)
        {
            if (status != Started) return;
            status = how;
            answer = result;
            code = error;
            /* nobody to tell: the application holds the operation itself if it wants it */
            release = handler == IntPtr.Zero && keep;
            if (release) keep = false;
            shown = dialog;
            dialog = null;
            uno = null;
        }
        if (shown != null)
        {
            shown.Closed -= Closed;
            /* a dialog that failed to show never closes */
            if (how == Error && Open == shown) Open = null;
        }
        if (release)
        {
            var self = Ccw.Get(this, Iid);
            Ccw.ComRelease(self);
            Ccw.ComRelease(self);
        }
        else Tell();
    }

    /* the application's handler, once there are both a handler and an end; queued, or run at once when set after the end */
    /* now: a handler set after the end runs in put_Completed, as WRL's AsyncBase does; never from Uno's events */
    void Tell(bool now = false)
    {
        IntPtr h;
        bool held;
        lock (this)
        {
            if (told || handler == IntPtr.Zero || status == Started) return;
            told = true;
            h = handler;
            held = keep;
            keep = false;
        }
        var self = Ccw.Get(this, Iid);
        void Done()
        {
            lock (this) handler = IntPtr.Zero;
            Ccw.ComRelease(h);
            Ccw.ComRelease(self);
            if (held) Ccw.ComRelease(self);
        }
        void Run()
        {
            try { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int>)(*(IntPtr**)h)[3])(h, self, status); }
            catch (Exception e) { Ccw.Log($"dialog completed handler: {e}"); }
            finally { Done(); }
        }
        if (now) Run();
        else if (context != null) context.Post(_ => Run(), null);
        else if (queue?.TryEnqueue(Run) != true)
        {
            Ccw.Log("ContentDialog: no dispatcher to run the completed handler on");
            Done();
        }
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
        bool ended;
        lock (self)
        {
            if (self.assigned) return E_ILLEGAL_DELEGATE_ASSIGNMENT;
            if (value == IntPtr.Zero) return 0;
            Ccw.ComAddRef(value);
            self.handler = value;
            self.assigned = true;
            ended = self.status != Started;
        }
        self.Tell(ended);
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCompleted(IntPtr block, IntPtr* value)
    {
        var self = Self(block);
        lock (self)
        {
            if (self.handler != IntPtr.Zero) Ccw.ComAddRef(self.handler);
            *value = self.handler;
        }
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetResults(IntPtr block, int* value)
    {
        var self = Self(block);
        *value = self.answer;
        /* Windows 10: a canceled dialog's operation answers None, without an error (probe focusdialogcancel) */
        return self.status switch { Completed or Canceled => 0, Started => unchecked((int)0x8000000E), _ => self.code };
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetId(IntPtr block, uint* id) { *id = Self(block).id; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetStatus(IntPtr block, int* status) { *status = Self(block).status; return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetErrorCode(IntPtr block, int* code) { *code = Self(block).status == Error ? Self(block).code : 0; return 0; }
    /* Windows hides the dialog; the operation ends Canceled */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Cancel(IntPtr block)
    {
        var self = Self(block);
        lock (self)
        {
            if (self.status != Started || self.uno is null) return 0;
            self.canceling = true;
        }
        /* any thread may cancel (a C++/WinRT application from a thread pool task); the dialog's thread does it, where Uno's
           cancellation callback runs Hide and so Closing */
        if (self.queue is { HasThreadAccess: false } queue)
        {
            if (!queue.TryEnqueue(self.CancelHere))
            {
                /* nothing canceled: a later close ends as it would have */
                lock (self) self.canceling = false;
                Ccw.Log("dialog cancel: the dialog's thread takes no work");
            }
        }
        else self.CancelHere();
        return 0;
    }

    /* on the dialog's thread. Uno's registration (useSynchronizationContext) runs inline there, so Hide and Closing happen
       inside uno.Cancel(); Canceling is cleared after it (and by Shut as well), so that no later Closing is held back */
    void CancelHere()
    {
        Windows.Foundation.IAsyncOperation<Mux.Controls.ContentDialogResult>? operation;
        Mux.Controls.ContentDialog? shown;
        lock (this)
        {
            if (status != Started || uno is null) return;
            operation = uno;
            shown = dialog;
        }
        Canceling = shown;
        try { operation.Cancel(); }
        catch (Exception e) { Ccw.Log($"dialog cancel: {e.Message}"); }
        finally { if (Canceling == shown) Canceling = null; }
    }
    /* the handler is let go; not while started */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Close(IntPtr block)
    {
        var self = Self(block);
        IntPtr h;
        lock (self)
        {
            if (self.status == Started) return E_ILLEGAL_STATE_CHANGE;
            if (self.told) return 0;
            h = self.handler;
            self.handler = IntPtr.Zero;
        }
        if (h != IntPtr.Zero) Ccw.ComRelease(h);
        return 0;
    }
}
