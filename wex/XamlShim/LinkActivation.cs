// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* Activations that are no launch: the application was opened with a link (ActivationKind.Protocol). The system raises the view's Activated
 * for them as for a launch, before Run or, when the application runs already, on the view's thread; XAML calls the application's
 * OnActivated with the arguments as they are. What a link says is never logged: links carry sign-in codes. */
namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Application
{
    const int KindLaunch = 0;
    static readonly Queue<IntPtr> waiting = new();

    /* args: IActivatedEventArgs, or null */
    internal static bool IsOther(IntPtr args)
    {
        int kind = KindLaunch;
        return args != IntPtr.Zero && ApplicationModel_Activation_IActivatedEventArgs_Call.get_Kind(args, &kind) >= 0 && kind != KindLaunch;
    }

    /* the view's thread: the application runs, or App is still being made and gets it after its first activation */
    internal static void Activated(IntPtr args)
    {
        if (launched) { Current?.Activate(args); return; }
        Ccw.ComAddRef(args);
        waiting.Enqueue(args);
    }

    internal void Activate(IntPtr args)
    {
        var overrides = Ccw.Get(this, Iids.UI_Xaml_IApplicationOverrides);
        int hr = UI_Xaml_IApplicationOverrides_Call.OnActivated(overrides, args);
        Ccw.Log($"OnActivated {hr:x8}");
        Ccw.ComRelease(overrides);
    }
}
