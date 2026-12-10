// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
using System.Runtime.InteropServices;
using global::Uno.UI.Hosting;

namespace XamlShim.Abi;

/* XAML Islands (Windows.UI.Xaml.Hosting): a desktop program that runs its own message loop shows XAML content in its
 * windows. WindowsXamlManager.InitializeForCurrentThread starts the Uno host on the calling thread without Uno's
 * loop: Uno's dispatcher posts to a message-only window of that thread, which the program's loop serves. The
 * program's Application (created before, composed with the shim's) gets its resources; no OnLaunched, as on Windows.
 * docs/uwp/XAML_ISLANDS.md in WineExplorer. */
static unsafe class Islands
{
    static readonly object gate = new();
    static int thread;            /* the islands thread, 0 before the first initialization */
    static volatile bool launched;

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int x, y, priv; }

    [DllImport("user32.dll")] static extern int PeekMessageW(MSG* msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern int TranslateMessage(MSG* msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(MSG* msg);
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr handles, uint ms, uint wake, uint flags);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();

    const int RPC_E_WRONG_THREAD = unchecked((int)0x8001010E);
    const int E_FAIL = unchecked((int)0x80004005);

    /* the Uno host on this thread, once; S_OK when it runs here */
    public static int EnsureStarted()
    {
        int self = GetCurrentThreadId();
        lock (gate)
        {
            if (thread == self && launched) return 0;
            if (thread != 0 && thread != self)
            {
                Ccw.Log($"islands: thread {self} after thread {thread}: one islands thread only");
                return RPC_E_WRONG_THREAD;
            }
            if (XamlShim.UnoHostApp.MainWindow != null)
            {
                Ccw.Log("islands: the Uno host already runs for Application.Start");
                return RPC_E_WRONG_THREAD;
            }
            thread = self;
        }
        var start = Environment.TickCount64;
        try
        {
            /* Win32Host's loop ends once all windows are closed and its queue is empty: marked closed before Run, it
             * serves the queued start and returns instead of owning the thread (Uno.Sdk 7.0.22, internal) */
            var force = typeof(global::Uno.UI.Runtime.Win32.Win32Host).GetMethod("ForceAllWindowsClosed",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                ?? throw new MissingMethodException("Win32Host.ForceAllWindowsClosed");
            force.Invoke(null, null);
            XamlShim.UnoHostApp.Launched = Launched;
            var host = UnoPlatformHostBuilder.Create()
                .App(() => new XamlShim.UnoHostApp())
                .UseWin32(UI_Xaml_Application_Factory.ChooseRenderer)
                .Build();
            host.Run();
        }
        catch (Exception e)
        {
            Ccw.Log($"islands: Uno host failed: {e}");
            return E_FAIL;
        }
        /* the start is queued on this thread's dispatcher window: serve it until Uno has launched */
        var quit = false;
        MSG msg = default;
        while (!launched && Environment.TickCount64 - start < 30000)
        {
            if (PeekMessageW(&msg, IntPtr.Zero, 0, 0, 1 /* PM_REMOVE */) == 0)
            {
                _ = MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, 50, 0x04FF /* QS_ALLINPUT */, 0x4 /* MWMO_INPUTAVAILABLE */);
                continue;
            }
            if (msg.message == 0x0012 /* WM_QUIT */) { quit = true; break; }
            _ = TranslateMessage(&msg);
            _ = DispatchMessageW(&msg);
        }
        if (quit) PostQuitMessage((int)msg.wParam);   /* the program's, not ours */
        Ccw.Log($"islands: Uno host on thread {self} {(launched ? "launched" : "did not launch")} in {Environment.TickCount64 - start} ms");
        return launched ? 0 : E_FAIL;
    }

    /* on this thread, from Uno's OnLaunched: the program's Application gets its resources */
    static void Launched()
    {
        var app = UI_Xaml_Application.Current;
        if (app != null)
        {
            try { app.SetResources(XbfLoader.LoadApplicationResources()); }
            catch (Exception e) { Ccw.Log($"islands: application resources failed: {e}"); app.SetResources(new Microsoft.UI.Xaml.ResourceDictionary()); }
        }
        else Ccw.Log("islands: no Application object");
        launched = true;
    }
}

public unsafe partial class UI_Xaml_Hosting_WindowsXamlManager
{
    /* as on Windows, a manager per call; XAML stays up on the thread (closing the last one is not taken down yet) */
    int IFoundation_IClosable_Abi.Close()
    {
        Ccw.Log("WindowsXamlManager.Close");
        return 0;
    }
}

public unsafe partial class UI_Xaml_Hosting_WindowsXamlManager_Factory
{
    int IUI_Xaml_Hosting_IWindowsXamlManagerStatics_Abi.InitializeForCurrentThread(IntPtr* result)
    {
        *result = IntPtr.Zero;
        int hr = Islands.EnsureStarted();
        Ccw.Log($"WindowsXamlManager.InitializeForCurrentThread {hr:x8}");
        if (hr < 0) return hr;
        *result = Ccw.GetDefault(new UI_Xaml_Hosting_WindowsXamlManager());
        return 0;
    }
}
