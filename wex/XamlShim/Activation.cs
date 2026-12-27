// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using XamlShim.Abi;

namespace XamlShim;

public static unsafe class Activation
{
    static readonly ConcurrentDictionary<string, ShimFactory> factories = new();

    /* called by xamlshim.dll (DllGetActivationFactory): an AddRef'd IActivationFactory for the class */
    [UnmanagedCallersOnly]
    public static int GetActivationFactory(char* name, IntPtr* factory)
    {
        try
        {
            var n = new string(name);
            *factory = IntPtr.Zero;
            /* only XAML's classes, those of WinUI 2 included where an application's package leaves them to us: the shim's other generated classes (Windows.UI.Composition wrappers over Uno's
             * compositor) exist only as objects XAML hands out; their names activate Wine's own classes. But two that are made from such an object (Interactions.cs) */
            if (!(n.StartsWith("Windows.UI.Xaml.", StringComparison.Ordinal) || n.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) || CompositionStatics.Activatable(n)) || !FactoryTable.Create.TryGetValue(n, out var make))
            {
                Ccw.Log($"no factory for {n}");
                return unchecked((int)0x80040111);   /* CLASS_E_CLASSNOTAVAILABLE */
            }
            var f = factories.GetOrAdd(n, _ => make());
            *factory = Ccw.Get(f, Ccw.IID_IActivationFactory);
            Ccw.Trace($"factory {n}");
            return 0;
        }
        catch (Exception e)
        {
            return Ccw.Fail("GetActivationFactory", e);
        }
    }
}
