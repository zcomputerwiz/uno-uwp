// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* Application.EnteredBackground and LeavingBackground: CoreApplication's events of these names, passed on with their sender
 * and arguments as Suspending and Resuming are (Wux.cs). At a launch the system raises LeavingBackground before the
 * application exists here (App is made inside the view's Run); that one is kept and given after OnLaunched. */
namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Application
{
    static readonly List<(long Token, IntPtr Handler)> entered = new(), leaving = new();
    static (IntPtr Sender, IntPtr Args)? early;
    static bool launched;

    int IUI_Xaml_IApplication2_Abi.add_EnteredBackground(IntPtr handler, long* token) => AddHandler(entered, handler, token);
    int IUI_Xaml_IApplication2_Abi.remove_EnteredBackground(long token) => RemoveHandler(entered, token);
    int IUI_Xaml_IApplication2_Abi.add_LeavingBackground(IntPtr handler, long* token) => AddHandler(leaving, handler, token);
    int IUI_Xaml_IApplication2_Abi.remove_LeavingBackground(long token) => RemoveHandler(leaving, token);

    static void RaiseEntered(IntPtr sender, IntPtr args) => Raise(entered, sender, args, "EnteredBackground");

    static void RaiseLeaving(IntPtr sender, IntPtr args)
    {
        if (launched) { Raise(leaving, sender, args, "LeavingBackground"); return; }
        if (sender != IntPtr.Zero) Ccw.ComAddRef(sender);
        if (args != IntPtr.Zero) Ccw.ComAddRef(args);
        early = (sender, args);
        Ccw.Trace("LeavingBackground before the launch: kept");
    }

    /* OnLaunched has returned (or OnActivated in its place) */
    internal static void Launched()
    {
        launched = true;
        while (waiting.Count > 0)
        {
            var args = waiting.Dequeue();
            Current?.Activate(args);
            Ccw.ComRelease(args);
        }
        if (early is not { } e) return;
        early = null;
        Raise(leaving, e.Sender, e.Args, "LeavingBackground");
        if (e.Sender != IntPtr.Zero) Ccw.ComRelease(e.Sender);
        if (e.Args != IntPtr.Zero) Ccw.ComRelease(e.Args);
    }

    /* core: the ICoreApplication of the process */
    internal static void WatchBackground(IntPtr core)
    {
        if (Ccw.QueryInterface(core, Iids.ApplicationModel_Core_ICoreApplication2, out var core2) < 0) return;
        static Guid Handler(string name, string args) =>
            PInterface.Iid($"pinterface({{9de1c535-6ae1-11e0-84e1-18a905bcc53f}};rc(Windows.ApplicationModel.{name};{{{args}}}))");
        Guid leavingIid = Handler("LeavingBackgroundEventArgs", "39c6ec9a-ae6e-46f9-a07a-cfc23f88733e"),
             enteredIid = Handler("EnteredBackgroundEventArgs", "f722dcc2-9827-403d-aaed-ecca9ac17398");
        IntPtr l = Ccw.Get(new NativeDelegate(leavingIid, RaiseLeaving), leavingIid), n = Ccw.Get(new NativeDelegate(enteredIid, RaiseEntered), enteredIid);
        long token;
        int hl = ApplicationModel_Core_ICoreApplication2_Call.add_LeavingBackground(core2, l, &token);
        int he = ApplicationModel_Core_ICoreApplication2_Call.add_EnteredBackground(core2, n, &token);
        Ccw.Log($"CoreApplication.LeavingBackground {hl:x8}, EnteredBackground {he:x8}");
        Ccw.ComRelease(l);
        Ccw.ComRelease(n);
        Ccw.ComRelease(core2);
    }
}
