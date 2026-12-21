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

    [StructLayout(LayoutKind.Sequential)]
    struct DispatcherQueueOptions { public int size, threadType, apartmentType; }
    [DllImport("coremessaging.dll")] static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);
    static IntPtr queueController;   /* kept for the life of the process, as the thread's XAML is */
    [DllImport("windows.ui.dll")] static extern int WineUICreateIslandCoreWindow(IntPtr* window);
    /* the islands thread's CoreWindow, kept for the life of the process */
    internal static IntPtr CoreWindow;

    const int RPC_E_WRONG_THREAD = unchecked((int)0x8001010E);
    const int E_FAIL = unchecked((int)0x80004005);

    /* set by Application.Start (CoreWindow programs): the islands start, which changes Uno's loop, is then refused */
    internal static volatile bool startedByApplicationStart;

    /* Uno.Sdk version the internal member below was checked against (XamlShim/global.json; docs/uwp/XAML_ISLANDS.md) */
    const string CheckedUnoSdk = "7.0.22";

    static string UnoVersion => typeof(global::Uno.UI.Runtime.Win32.Win32Host).Assembly.GetName().Version?.ToString() ?? "unknown";

    /* Win32Host.ForceAllWindowsClosed, internal: looked up once; null when missing or of another signature */
    static readonly Lazy<System.Reflection.MethodInfo?> forceAllWindowsClosed = new(() =>
    {
        var m = typeof(global::Uno.UI.Runtime.Win32.Win32Host).GetMethod("ForceAllWindowsClosed",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
            null, Type.EmptyTypes, null);
        return m != null && m.ReturnType == typeof(void) ? m : null;
    });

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
            if (startedByApplicationStart || XamlShim.UnoHostApp.MainWindow != null)
            {
                Ccw.Log("islands: the Uno host already runs for Application.Start");
                return RPC_E_WRONG_THREAD;
            }
            thread = self;
        }
        var start = Environment.TickCount64;
        /* as on Windows, the islands thread has a DispatcherQueue afterwards (Snipping Tool takes GetForCurrentThread
         * without a check); a thread that has one already keeps it (the call fails) */
        var options = new DispatcherQueueOptions { size = sizeof(DispatcherQueueOptions), threadType = 2 /* DQTYPE_THREAD_CURRENT */, apartmentType = 0 /* DQTAT_COM_NONE */ };
        int dq = CreateDispatcherQueueController(options, out queueController);
        Ccw.Log($"islands: DispatcherQueue for thread {self}: {dq:x8}");
        /* and a hidden CoreWindow, which is Window.Current's (Snipping Tool's canvas takes
         * CoreWindow.GetForCurrentThread without a check); Wine's windows.ui makes it */
        try
        {
            IntPtr window;
            int cw = WineUICreateIslandCoreWindow(&window);
            if (cw >= 0) CoreWindow = window;
            Ccw.Log($"islands: CoreWindow for thread {self}: {cw:x8}");
        }
        catch (EntryPointNotFoundException) { Ccw.Log("islands: this windows.ui makes no CoreWindow for an islands thread"); }
        if (forceAllWindowsClosed.Value is not { } force)
        {
            Ccw.Log($"ERR islands: Uno's internal Win32Host.ForceAllWindowsClosed (static, no arguments, void; checked " +
                    $"against Uno.Sdk {CheckedUnoSdk}) is missing or changed in this Uno ({UnoVersion}): XAML Islands " +
                    "cannot run without taking over the thread's message loop");
            return E_FAIL;
        }
        try
        {
            /* Win32Host's loop ends once all windows are closed and its queue is empty: marked closed before Run, it
             * serves the queued start and returns instead of owning the thread. Islands path only: Application.Start
             * (CoreWindow programs) never comes here (startedByApplicationStart). */
            force.Invoke(null, null);
            XamlShim.UnoHostApp.Launched = Launched;
            XamlShim.UnoLog.Hook();
            var host = UnoPlatformHostBuilder.Create()
                .App(() => new XamlShim.UnoHostApp())
                .FontProvider(FamilyListFonts.Create())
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

/* a DesktopWindowXamlSource: a Uno window of its own, made a hidden 0x0 child of the program's window by AttachToWindow
 * (the island window); the program sizes and shows it. Content is the Uno window's content. Windows' island is a
 * DComp bridge window of class Windows.UI.Composition.DesktopWindowContentBridge: ours is Uno's window class, which
 * programs do not look at (docs/uwp/XAML_ISLANDS.md: the backdrop under the island is opaque). */
public unsafe partial class UI_Xaml_Hosting_DesktopWindowXamlSource
{
    static readonly Guid IID_IDesktopWindowXamlSourceNative = new("3cbcf1bf-2f76-4e9c-96ab-e84b37972554");
    static readonly Guid IID_IDesktopWindowXamlSourceNative2 = new("e3dcd8c7-3057-4692-99c3-7b7720afda31");
    static readonly IntPtr nativeVtbl = MakeNativeVtbl();

    Microsoft.UI.Xaml.Window? window;
    IntPtr hwnd;
    bool closed;
    /* every island, for its window procedure (UI thread only) */
    static readonly List<UI_Xaml_Hosting_DesktopWindowXamlSource> sources = new();

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(IID_IDesktopWindowXamlSourceNative, nativeVtbl, _ => true), (IID_IDesktopWindowXamlSourceNative2, nativeVtbl, _ => true)];

    static IntPtr MakeNativeVtbl()
    {
        var v = (IntPtr*)System.Runtime.CompilerServices.RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Xaml_Hosting_DesktopWindowXamlSource), sizeof(IntPtr) * 6);
        var inspectable = stackalloc IntPtr[6];
        Ccw.FillInspectable(inspectable);
        v[0] = inspectable[0];
        v[1] = inspectable[1];
        v[2] = inspectable[2];
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&AttachToWindow;
        v[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetWindowHandle;
        v[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int*, int>)&PreTranslateMessage;
        return (IntPtr)v;
    }

    [DllImport("user32.dll")] static extern int IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    /* 32-bit user32 has no ...LongPtr exports (the SDK maps them to GetWindowLongW/SetWindowLongW) */
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLong64(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLong64(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong32(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong32(IntPtr hwnd, int index, int value);
    static IntPtr GetWindowLongPtrW(IntPtr hwnd, int index) =>
        IntPtr.Size == 8 ? GetWindowLong64(hwnd, index) : (IntPtr)GetWindowLong32(hwnd, index);
    static IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value) =>
        IntPtr.Size == 8 ? SetWindowLong64(hwnd, index, value) : (IntPtr)SetWindowLong32(hwnd, index, unchecked((int)(long)value));
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int left, top, right, bottom; }
    [DllImport("user32.dll")] static extern int GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern int GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr hwnd, IntPtr rgn);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr rgn, int redraw);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern int GetClipBox(IntPtr dc, out RECT rect);
    [DllImport("gdi32.dll")] static extern int GetRandomRgn(IntPtr dc, IntPtr rgn, int which);
    [DllImport("gdi32.dll")] static extern int GetRgnBox(IntPtr rgn, out RECT rect);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] static extern int DeleteObject(IntPtr o);
    [DllImport("user32.dll")] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern int SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern int ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern int EnumThreadWindows(int thread, delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int> f, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr hwnd, char* name, int count);
    [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();

    static readonly List<IntPtr> enumerated = new();

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static int CollectUno(IntPtr h, IntPtr param)
    {
        char* name = stackalloc char[64];
        int n = GetClassNameW(h, name, 64);
        if (new string(name, 0, Math.Max(0, n)).StartsWith("UnoPlatform", StringComparison.Ordinal)) enumerated.Add(h);
        return 1;
    }

    static HashSet<IntPtr> UnoWindows()
    {
        enumerated.Clear();
        _ = EnumThreadWindows(GetCurrentThreadId(), &CollectUno, IntPtr.Zero);
        return [.. enumerated];
    }

    /* the Uno window, created hidden on first use; its native window is the one that was not there before */
    Microsoft.UI.Xaml.Window Window()
    {
        if (window != null) return window;
        var before = UnoWindows();
        window = new Microsoft.UI.Xaml.Window();
        var created = UnoWindows();
        created.ExceptWith(before);
        hwnd = created.FirstOrDefault();
        sources.Add(this);
        Ccw.Log($"DesktopWindowXamlSource: Uno window {hwnd:x} ({created.Count} new)");
        return window;
    }

    const int GWL_STYLE = -16;
    const long WS_CHILD = 0x40000000, WS_POPUP = 0x80000000, WS_CAPTION = 0xC00000, WS_THICKFRAME = 0x40000, WS_SYSMENU = 0x80000,
               WS_MINIMIZEBOX = 0x20000, WS_MAXIMIZEBOX = 0x10000, WS_VISIBLE = 0x10000000;
    const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20, SWP_HIDEWINDOW = 0x80;
    const int E_INVALIDARG = unchecked((int)0x80070057), RO_E_CLOSED = unchecked((int)0x80000013), E_FAIL = unchecked((int)0x80004005);

    int Attach(IntPtr parent)
    {
        if (closed) return RO_E_CLOSED;
        if (IsWindow(parent) == 0) return E_INVALIDARG;
        var w = Window();
        if (hwnd == IntPtr.Zero) return E_FAIL;
        var style = (long)GetWindowLongPtrW(hwnd, GWL_STYLE);
        style = (style & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_VISIBLE)) | WS_CHILD;
        _ = SetWindowLongPtrW(hwnd, GWL_STYLE, (IntPtr)style);
        /* no frame, no region: a themed frame region the window got as a top-level (its first size, 1024x640) would
         * keep clipping the island after it grows */
        _ = SetWindowRgn(hwnd, IntPtr.Zero, 0);
        var previous = SetParent(hwnd, parent);
        if (!islandProcs.ContainsKey(hwnd))
            islandProcs[hwnd] = SetWindowLongPtrW(hwnd, GWLP_WNDPROC, (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, IntPtr>)&IslandProc);
        /* Uno renders once its window is activated: shown as a child, then hidden at 0x0 at the client origin as on
         * Windows, until the program places it */
        w.Activate();
        _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_HIDEWINDOW);
        Ccw.Log($"DesktopWindowXamlSource.AttachToWindow({parent:x}): island {hwnd:x}, previous parent {previous:x}, " +
                $"window procedure {GetWindowLongPtrW(hwnd, GWLP_WNDPROC):x} (Uno's {(islandProcs.TryGetValue(hwnd, out var uno) ? uno : 0):x})");
        return 0;
    }

    const int GWLP_WNDPROC = -4;
    const uint WM_WINDOWPOSCHANGING = 0x0046, WM_NCDESTROY = 0x0082, SWP_NOMOVE = 0x2;
    static readonly Dictionary<IntPtr, IntPtr> islandProcs = new();

    [DllImport("user32.dll")] static extern IntPtr CallWindowProcW(IntPtr proc, IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetWindowRect(IntPtr hwnd, int* rect);

    struct WINDOWPOS { public IntPtr hwnd, after; public int x, y, cx, cy; public uint flags; }

    /* Uno sets its window to its own window rectangle at times (a frame change, a min/max size change): screen
     * coordinates, which for a child window move it away by its parent's client origin. Such a move to where the
     * window already is on the screen is no move. */
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static IntPtr IslandProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        if (!islandProcs.TryGetValue(h, out var old)) return IntPtr.Zero;
        /* a stroke over an InkCanvas is the ink's before the XAML tree's, as on Windows. An exception must not leave
         * a window procedure (it would end the process): it is logged and the message goes on to Uno's procedure. */
        try
        {
            if (msg is >= 0x0245 and <= 0x0247 or 0x024C && Microsoft.UI.Xaml.Controls.InkCanvas.IndependentInput(h, msg, w)) return IntPtr.Zero;
        }
        catch (Exception e) { Ccw.Log($"exception in the island's window procedure, message {msg:x}: {e}"); }
        if (msg == WM_WINDOWPOSCHANGING)
        {
            var pos = (WINDOWPOS*)l;
            int* r = stackalloc int[4];
            if ((pos->flags & SWP_NOMOVE) == 0 && GetWindowRect(h, r) != 0 && pos->x == r[0] && pos->y == r[1])
                pos->flags |= SWP_NOMOVE;
            if (Ccw.Calls && (pos->flags & 0x1 /* SWP_NOSIZE */) == 0)
                Ccw.Log($"island {h:x} placed: {pos->x},{pos->y} {pos->cx}x{pos->cy} flags {pos->flags:x}");
        }
        else if (msg == WM_NCDESTROY)
        {
            islandProcs.Remove(h);
            _ = SetWindowLongPtrW(h, GWLP_WNDPROC, old);
        }
        var r2 = CallWindowProcW(old, h, msg, w, l);
        if (msg == 0x0005 /* WM_SIZE */ && Ccw.Calls)
            try { Ccw.Log($"island {h:x} WM_SIZE {(long)l & 0xffff}x{((long)l >> 16) & 0xffff}: " +
                    string.Join(", ", sources.Where(s => s.hwnd == h).Select(s => $"bounds {s.window?.Bounds}, content {(s.window?.Content as Microsoft.UI.Xaml.FrameworkElement)?.ActualWidth}x{(s.window?.Content as Microsoft.UI.Xaml.FrameworkElement)?.ActualHeight}, {RenderInfo(s.window?.Content)}"))); }
            catch (Exception e) { Ccw.Log($"exception in the island {h:x} WM_SIZE log: {e.Message}"); }
        return r2;
    }

    /* diagnostics: an element's composition visual (size, offset, clip) and its children's */
    static string VisualInfo(Microsoft.UI.Xaml.UIElement e)
    {
        try
        {
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var v = e.GetType().GetProperty("Visual", all)?.GetValue(e) as Microsoft.UI.Composition.Visual;
            if (v == null) return "no visual";
            var text = $"visual {v.GetType().Name} {v.Size} offset {v.Offset} clip {v.Clip?.GetType().Name}";
            if (v is Microsoft.UI.Composition.ContainerVisual c)
                foreach (var child in c.Children)
                    text += $" [{child.GetType().Name} {child.Size} offset {child.Offset} clip {child.Clip?.GetType().Name}" +
                            (child is Microsoft.UI.Composition.SpriteVisual sv && sv.Brush is Microsoft.UI.Composition.CompositionSurfaceBrush sb
                                ? $" brush stretch {sb.Stretch} surface {sb.Surface?.GetType().Name} {sb.Surface?.GetType().GetProperty("Size", all)?.GetValue(sb.Surface)}" : $" brush {(child as Microsoft.UI.Composition.SpriteVisual)?.Brush?.GetType().Name}") + "]";
            return text;
        }
        catch (Exception x) { return $"visual info failed: {x.GetType().Name} {x.Message}"; }
    }

    /* what the composition target renders at: the root's bounds and scale it took from XamlRoot.Changed */
    static string RenderInfo(Microsoft.UI.Xaml.UIElement? content)
    {
        try
        {
            if (content == null) return "no content";
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var root = content.XamlRoot;
            while (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(content) is Microsoft.UI.Xaml.UIElement p) content = p;
            var visual = content.GetType().GetProperty("Visual", all)?.GetValue(content);
            var ct = visual?.GetType().GetProperty("CompositionTarget", all)?.GetValue(visual);
            var b = ct?.GetType().GetField("_xamlRootBounds", all)?.GetValue(ct);
            var sc = ct?.GetType().GetField("_xamlRootRasterizationScale", all)?.GetValue(ct);
            return $"xamlroot {root?.Size} scale {root?.RasterizationScale}, target {(ct == null ? "none" : $"{b} x{sc}")}";
        }
        catch (Exception e) { return $"render info failed: {e.GetType().Name}"; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static int AttachToWindow(IntPtr block, IntPtr parent)
    {
        try { return ((UI_Xaml_Hosting_DesktopWindowXamlSource)Ccw.Target(block)).Attach(parent); }
        catch (Exception e) { return Ccw.Fail("DesktopWindowXamlSource.AttachToWindow", e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static int GetWindowHandle(IntPtr block, IntPtr* result)
    {
        try
        {
            var self = (UI_Xaml_Hosting_DesktopWindowXamlSource)Ccw.Target(block);
            /* NULL until attached, as on Windows */
            *result = self.window != null && !self.closed && IsWindow(self.hwnd) != 0 && (long)GetWindowLongPtrW(self.hwnd, GWL_STYLE) is var s && (s & WS_CHILD) != 0 ? self.hwnd : IntPtr.Zero;
            return 0;
        }
        catch (Exception e) { return Ccw.Fail("DesktopWindowXamlSource.get_WindowHandle", e); }
    }

    /* keyboard: step 3 (BNPAD-26); for now the program handles every message itself */
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static int PreTranslateMessage(IntPtr block, IntPtr msg, int* result)
    {
        *result = 0;
        return 0;
    }

    int IUI_Xaml_Hosting_IDesktopWindowXamlSource_Abi.put_Content(IntPtr value)
    {
        var w = Window();
        w.Content = Shim.UnoOf(value) as Microsoft.UI.Xaml.UIElement;
        Ccw.Log($"DesktopWindowXamlSource.Content = {w.Content?.GetType().Name ?? "null"}");
        ScheduleNamedDump(w.Content);
        return 0;
    }

    /* XAMLSHIM_DUMP="Name,Name": 10 s after the content is set, the visual subtree (4 levels) of the elements with these
     * names, template parts included: type, size, visibility, opacity (lab diagnostics) */
    static void ScheduleNamedDump(Microsoft.UI.Xaml.UIElement? content)
    {
        if (content == null || Environment.GetEnvironmentVariable("XAMLSHIM_DUMP") is not { Length: > 0 } list) return;
        var names = new HashSet<string>(list.Split(',', StringSplitOptions.RemoveEmptyEntries));
        var timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.CreateTimer();
        if (timer == null) return;
        timer.Interval = TimeSpan.FromSeconds(10);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            void Dump(Microsoft.UI.Xaml.DependencyObject o, int level)
            {
                var f = o as Microsoft.UI.Xaml.FrameworkElement;
                Ccw.Log($"dump {new string(' ', level * 2)}{o.GetType().Name} '{f?.Name}' {f?.ActualWidth:0}x{f?.ActualHeight:0} vis {(o as Microsoft.UI.Xaml.UIElement)?.Visibility} " +
                        $"opacity {(o as Microsoft.UI.Xaml.UIElement)?.Opacity}" +
                        (o is Microsoft.UI.Xaml.UIElement u && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(o) is Microsoft.UI.Xaml.UIElement up
                            ? $" at {u.TransformToVisual(up).TransformPoint(default)} abs {u.TransformToVisual(content).TransformPoint(default)} clip {u.Clip?.Rect}" : "") +
                        (o is Microsoft.UI.Xaml.Controls.TextBlock tb ? $" text '{tb.Text}' desired {tb.DesiredSize} foreground {(tb.Foreground as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color}" : "") +
                        (o is Microsoft.UI.Xaml.Controls.Panel pn && pn.Background is { } pb ? $" background {pb.GetType().Name} {(pb as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color}{(pb as Microsoft.UI.Xaml.Media.ImageBrush)?.ImageSource?.GetType().Name} {VisualInfo(pn)}" : "") +
                        (o is Microsoft.UI.Xaml.Controls.Border bd && bd.Background is { } bb ? $" background {bb.GetType().Name} {(bb as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color}" : "") +
                        (o is Microsoft.UI.Xaml.Controls.Image im ? $" stretch {im.Stretch} source {(im.Source as Microsoft.UI.Xaml.Media.Imaging.BitmapSource)?.PixelWidth}x{(im.Source as Microsoft.UI.Xaml.Media.Imaging.BitmapSource)?.PixelHeight} {VisualInfo(im)}" : "") +
                        (o is Microsoft.UI.Xaml.Controls.FontIcon fi ? $" glyph U+{(fi.Glyph.Length > 0 ? ((int)fi.Glyph[0]).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) : "")} font {fi.FontFamily?.Source}" : "") +
                        (o is Microsoft.UI.Xaml.Controls.CommandBar cb ? $" overflow {cb.OverflowButtonVisibility} effective {cb.CommandBarTemplateSettings?.EffectiveOverflowButtonVisibility} secondary {cb.SecondaryCommands.Count} cliprect {cb.TemplateSettings?.ClipRect} compact delta {cb.TemplateSettings?.CompactVerticalDelta} closed {cb.ClosedDisplayMode} open {cb.IsOpen}" : "") +
                        (o is Microsoft.UI.Xaml.UIElement ce && ce.Clip is { } geometry ? $" clip transform {(geometry.Transform as Microsoft.UI.Xaml.Media.TranslateTransform)?.Y}" : ""));
                if (level >= 6) return;
                int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(o);
                for (int i = 0; i < n; i++) Dump(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(o, i), level + 1);
            }
            void Find(Microsoft.UI.Xaml.DependencyObject o, int depth)
            {
                if (depth > 200) return;
                if (o is Microsoft.UI.Xaml.FrameworkElement f && names.Contains(f.Name))
                {
                    /* the ancestors' sizes and clips: where the element is cut off */
                    for (var p = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(o); p is Microsoft.UI.Xaml.FrameworkElement a; p = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(p))
                        Ccw.Log($"dump ancestor {a.GetType().Name} '{a.Name}' {a.ActualWidth:0}x{a.ActualHeight:0} abs {a.TransformToVisual(content).TransformPoint(default)} clip {a.Clip?.Rect} vis {a.Visibility}");
                    Dump(o, 0);
                }
                int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(o);
                for (int i = 0; i < n; i++) Find(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(o, i), depth + 1);
            }
            /* "*": the island's root itself */
            if (names.Contains("*"))
            {
                Ccw.Log($"dump render: {RenderInfo(content)}");
                char* kn = stackalloc char[64];
                foreach (var s in sources.Where(s => s.window?.Content == content))
                    for (IntPtr w = s.hwnd; w != IntPtr.Zero; w = GetAncestor(w, 1 /* GA_PARENT */))
                    {
                        RECT wr, cr;
                        _ = GetWindowRect(w, out wr);
                        _ = GetClientRect(w, out cr);
                        var dc = GetDC(w);
                        var rgn = CreateRectRgn(0, 0, 0, 0);
                        RECT clip, vis = default;
                        _ = GetClipBox(dc, out clip);
                        if (GetRandomRgn(dc, rgn, 4 /* SYSRGN */) == 1) _ = GetRgnBox(rgn, out vis);
                        var wrgn = CreateRectRgn(0, 0, 0, 0);
                        int wk = GetWindowRgn(w, wrgn);
                        RECT wb = default;
                        if (wk > 1) _ = GetRgnBox(wrgn, out wb);
                        Ccw.Log($"dump window {w:x} window region kind {wk} box {wb.left},{wb.top}-{wb.right},{wb.bottom}");
                        _ = DeleteObject(wrgn);
                        _ = DeleteObject(rgn);
                        _ = ReleaseDC(w, dc);
                        Ccw.Log($"dump window {w:x} dc clip box {clip.left},{clip.top}-{clip.right},{clip.bottom} visible region {vis.left},{vis.top}-{vis.right},{vis.bottom}");
                        if (w != s.hwnd && GetAncestor(w, 1) != IntPtr.Zero)
                            for (IntPtr k = GetWindow(w, 5 /* GW_CHILD */); k != IntPtr.Zero; k = GetWindow(k, 2 /* GW_HWNDNEXT */))
                            {
                                RECT kr;
                                int kl = GetClassNameW(k, kn, 64);
                                _ = GetWindowRect(k, out kr);
                                Ccw.Log($"dump   child {k:x} '{new string(kn, 0, Math.Max(0, kl))}' rect {kr.left},{kr.top}-{kr.right},{kr.bottom} style {GetWindowLongPtrW(k, -16):x} exstyle {GetWindowLongPtrW(k, -20):x}");
                            }
                        Ccw.Log($"dump window {w:x} rect {wr.left},{wr.top}-{wr.right},{wr.bottom} client {cr.right}x{cr.bottom} style {GetWindowLongPtrW(w, -16):x} exstyle {GetWindowLongPtrW(w, -20):x} dpi {GetDpiForWindow(w)} awareness {GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(w))}");
                    }
                Dump(content, 0);
            }
            else Find(content, 0);
        };
        timer.Start();
    }

    int IUI_Xaml_Hosting_IDesktopWindowXamlSource_Abi.get_Content(IntPtr* result)
    {
        var content = window?.Content;
        *result = content != null ? Ccw.Get(Shim.For(content), Iids.UI_Xaml_IUIElement) : IntPtr.Zero;
        return 0;
    }

    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("user32.dll")] static extern int IsChild(IntPtr parent, IntPtr child);

    /* the thread's keyboard focus is the island window or inside it */
    int IUI_Xaml_Hosting_IDesktopWindowXamlSource_Abi.get_HasFocus(byte* result)
    {
        var focus = GetFocus();
        *result = (byte)(!closed && hwnd != IntPtr.Zero && focus != IntPtr.Zero && (focus == hwnd || IsChild(hwnd, focus) != 0) ? 1 : 0);
        return 0;
    }

    [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr hwnd);

    /* NavigateFocus: the host moves the keyboard focus into the island: the island window takes the thread's focus,
     * then the island's first element (First, and the other directions), its last (Last), or for Programmatic and
     * Restore the element that last had the focus in it, else its first. WasFocusMoved: the island has the focus. */
    int IUI_Xaml_Hosting_IDesktopWindowXamlSource_Abi.NavigateFocus(IntPtr request, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (closed) return RO_E_CLOSED;
        if (request == IntPtr.Zero) return E_INVALIDARG;
        var reason = (Shim.UnoOf(request) as Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationRequest)?.Reason
                     ?? Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationReason.Programmatic;
        bool moved = false;
        if (hwnd != IntPtr.Zero && window?.Content is Microsoft.UI.Xaml.UIElement content)
        {
            _ = SetFocus(hwnd);
            var focused = content.XamlRoot != null ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(content.XamlRoot) : null;
            bool keep = reason is Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationReason.Programmatic or
                                  Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationReason.Restore &&
                        focused is Microsoft.UI.Xaml.DependencyObject d && IsInside(d, content);
            if (!keep)
            {
                var target = reason == Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationReason.Last
                    ? Microsoft.UI.Xaml.Input.FocusManager.FindLastFocusableElement(content)
                    : Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(content);
                if (target is Microsoft.UI.Xaml.UIElement element) element.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            }
            var focus = GetFocus();
            moved = focus != IntPtr.Zero && (focus == hwnd || IsChild(hwnd, focus) != 0);
        }
        Ccw.Log($"DesktopWindowXamlSource.NavigateFocus({reason}): moved {moved}");
        *result = Ccw.Get(Shim.For(new Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationResult(moved)),
                          Iids.UI_Xaml_Hosting_IXamlSourceFocusNavigationResult);
        return 0;
    }

    static bool IsInside(Microsoft.UI.Xaml.DependencyObject o, Microsoft.UI.Xaml.UIElement root)
    {
        for (var p = o; p != null; p = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(p))
            if (ReferenceEquals(p, root)) return true;
        return false;
    }

    /* the focus events (TakeFocusRequested: focus leaves the island; GotFocus: it enters from the host) keep their
     * handlers but are not raised: Tab inside the island cycles through its elements as Uno does in a window, which is
     * what a program whose window is only the island sees on Windows too (Snipping Tool's Tab and Shift+Tab order is
     * the same in the lab as on Windows, UI Automation host probe 2026-12-11). A host with Win32 controls beside an island would need them
     * (docs/uwp/XAML_ISLANDS.md, step 3). */
    readonly System.Collections.Concurrent.ConcurrentDictionary<long, IntPtr> focusHandlers = new();
    static int focusNoted;

    int AddFocusHandler(string name, IntPtr handler, long* token)
    {
        if (Interlocked.Exchange(ref focusNoted, 1) == 0) Ccw.Log($"DesktopWindowXamlSource.{name}: handlers kept, focus events not raised yet");
        Ccw.ComAddRef(handler);
        *token = Shim.Token();
        focusHandlers[*token] = handler;
        return 0;
    }

    int RemoveFocusHandler(long token)
    {
        if (focusHandlers.TryRemove(token, out var handler)) Ccw.ComRelease(handler);
        return 0;
    }

    int IUI_Xaml_Hosting_IDesktopWindowXamlSource_Abi.add_TakeFocusRequested(IntPtr handler, long* result) => AddFocusHandler("TakeFocusRequested", handler, result);
    int IUI_Xaml_Hosting_IDesktopWindowXamlSource_Abi.remove_TakeFocusRequested(long token) => RemoveFocusHandler(token);
    int IUI_Xaml_Hosting_IDesktopWindowXamlSource_Abi.add_GotFocus(IntPtr handler, long* result) => AddFocusHandler("GotFocus", handler, result);
    int IUI_Xaml_Hosting_IDesktopWindowXamlSource_Abi.remove_GotFocus(long token) => RemoveFocusHandler(token);

    int IFoundation_IClosable_Abi.Close()
    {
        if (closed) return 0;
        closed = true;
        Ccw.Log($"DesktopWindowXamlSource.Close: island {hwnd:x}");
        try { window?.Close(); }
        catch (Exception e) { Ccw.Log($"DesktopWindowXamlSource.Close: {e.Message}"); }
        return 0;
    }
}

public unsafe partial class UI_Xaml_Hosting_DesktopWindowXamlSource_Factory
{
    int IUI_Xaml_Hosting_IDesktopWindowXamlSourceFactory_Abi.CreateInstance(IntPtr baseInterface, IntPtr* innerInterface, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (innerInterface != null) *innerInterface = IntPtr.Zero;
        int hr = Islands.EnsureStarted();   /* Windows needs InitializeForCurrentThread first; a source alone starts XAML too */
        if (hr < 0) return hr;
        return Shim.Compose(new UI_Xaml_Hosting_DesktopWindowXamlSource(), baseInterface, innerInterface, result);
    }
}

/* the members of the focus navigation request with a GUID, which the generator leaves out */
public unsafe partial class UI_Xaml_Hosting_XamlSourceFocusNavigationRequest
{
    int IUI_Xaml_Hosting_IXamlSourceFocusNavigationRequest_Abi.get_CorrelationId(Guid* result)
    {
        *result = ((Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationRequest)UnoObject!).CorrelationId;
        return 0;
    }
}

public unsafe partial class UI_Xaml_Hosting_XamlSourceFocusNavigationRequest_Factory
{
    int IUI_Xaml_Hosting_IXamlSourceFocusNavigationRequestFactory_Abi.CreateInstanceWithHintRectAndCorrelationId(int reason, Foundation_Rect hintRect,
                                                                                                                Guid correlationId, IntPtr* result)
    {
        var request = new Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationRequest((Microsoft.UI.Xaml.Hosting.XamlSourceFocusNavigationReason)reason,
                                                                                   new Windows.Foundation.Rect(hintRect.X, hintRect.Y, hintRect.Width, hintRect.Height),
                                                                                   correlationId);
        *result = Ccw.Get(Shim.For(request), Iids.UI_Xaml_Hosting_IXamlSourceFocusNavigationRequest);
        return 0;
    }
}

/* IXamlSourceTransparency (documented, IInspectable: get_ and put_IsBackgroundTransparent), on the thread's Window: an
 * islands program asks for it (Snipping Tool). The value is kept; the island's backdrop stays opaque
 * (docs/uwp/XAML_ISLANDS.md). */
public unsafe partial class UI_Xaml_Window
{
    static readonly Guid IID_IXamlSourceTransparency = new("06636c29-5a17-458d-8ea2-2422d997a922");
    static readonly IntPtr transparencyVtbl = MakeTransparencyVtbl();
    static bool backgroundTransparent;

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [(IID_IXamlSourceTransparency, transparencyVtbl, _ => true)];

    static IntPtr MakeTransparencyVtbl()
    {
        var v = (IntPtr*)System.Runtime.CompilerServices.RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Xaml_Window), sizeof(IntPtr) * 8);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&GetBackgroundTransparent;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte, int>)&SetBackgroundTransparent;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static int GetBackgroundTransparent(IntPtr block, byte* value)
    {
        *value = backgroundTransparent ? (byte)1 : (byte)0;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static int SetBackgroundTransparent(IntPtr block, byte value)
    {
        backgroundTransparent = value != 0;
        Ccw.Log($"IXamlSourceTransparency.IsBackgroundTransparent = {backgroundTransparent} (the island backdrop stays opaque)");
        return 0;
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
