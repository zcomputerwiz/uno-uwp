// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* Windows.UI.Xaml.DependencyObjectCollection, which applications derive from (the behaviours of XAML Behaviors): a
 * DependencyObject with IVector<DependencyObject>, IIterable and IObservableVector over Uno's; VectorChanged is raised. And a
 * plain Uno state trigger behind one that an application derives from StateTriggerBase in code (Uno's base is abstract). */
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Foundation.Collections;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_DependencyObjectCollection : IVectorOwner
{
    static readonly Guid observable = PInterface.Iid("pinterface({5917eb53-50b4-4a0d-b309-65862b3f1dbc};rc(Windows.UI.Xaml.DependencyObject;" +
                                                     PInterface.Sig(Iids.UI_Xaml_IDependencyObject) + "))");

    VectorShim? vector;
    readonly Dictionary<long, (VectorChangedEventHandler<Mux.DependencyObject> Uno, HeldHandler Native)> handlers = new();

    Mux.DependencyObjectCollection Collection => (Mux.DependencyObjectCollection)UnoObject!;

    public VectorShim Vector => vector ??= new VectorShim(new AbiList<Mux.DependencyObject>(Collection),
        ("Windows.UI.Xaml.DependencyObject", Iids.UI_Xaml_IDependencyObject), "Windows.UI.Xaml.DependencyObjectCollection");

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => Vector.CustomInterfaces;
    internal override Guid? DefaultInterface => Vector.DefaultInterface;

    public int AddVectorChanged(IntPtr handler, long* token)
    {
        if (handler == IntPtr.Zero) return unchecked((int)0x80070057);   /* E_INVALIDARG */
        var held = new HeldHandler(handler);
        VectorChangedEventHandler<Mux.DependencyObject> uno = (_, e) =>
        {
            var h = held.Take();
            if (h == IntPtr.Zero) return;
            IntPtr sender = Ccw.Get(this, observable), args = Ccw.Get(new VectorChangedArgs((int)e.CollectionChange, e.Index), VectorChangedArgs.Iid);
            try
            {
                int hr = Shim.Invoke(h, sender, args);
                if (hr < 0) Ccw.Log($"VectorChanged handler returned {hr:x8}");
            }
            finally { Ccw.ComRelease(sender); Ccw.ComRelease(args); Ccw.ComRelease(h); }
        };
        *token = Shim.Token();
        handlers[*token] = (uno, held);
        Collection.VectorChanged += uno;
        return 0;
    }

    public int RemoveVectorChanged(long token)
    {
        if (!handlers.Remove(token, out var h)) return 0;
        Collection.VectorChanged -= h.Uno;
        h.Native.Remove();
        return 0;
    }
}

/* The lists of Windows.UI.Composition an application fills: the shapes of a ShapeVisual and the stops of a gradient brush.
 * They have IVector and IIterable; nobody hears of changes. */
public unsafe partial class UI_Composition_CompositionShapeCollection : IVectorOwner
{
    VectorShim? vector;

    public VectorShim Vector => vector ??= new VectorShim(
        new AbiList<Microsoft.UI.Composition.CompositionShape>((Microsoft.UI.Composition.CompositionShapeCollection)UnoObject!),
        ("Windows.UI.Composition.CompositionShape", Iids.UI_Composition_ICompositionShape), "Windows.UI.Composition.CompositionShapeCollection");

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => Vector.CustomInterfaces;
    internal override Guid? DefaultInterface => Vector.DefaultInterface;
    public int AddVectorChanged(IntPtr handler, long* token) { *token = Shim.Token(); return 0; }
    public int RemoveVectorChanged(long token) => 0;
}

public unsafe partial class UI_Composition_CompositionColorGradientStopCollection : IVectorOwner
{
    VectorShim? vector;

    public VectorShim Vector => vector ??= new VectorShim(
        new AbiList<Microsoft.UI.Composition.CompositionColorGradientStop>((Microsoft.UI.Composition.CompositionColorGradientStopCollection)UnoObject!),
        ("Windows.UI.Composition.CompositionColorGradientStop", Iids.UI_Composition_ICompositionColorGradientStop),
        "Windows.UI.Composition.CompositionColorGradientStopCollection");

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => Vector.CustomInterfaces;
    public int AddVectorChanged(IntPtr handler, long* token) { *token = Shim.Token(); return 0; }
    public int RemoveVectorChanged(long token) => 0;
}

/* The children of a visual can also be gone through (IIterable<Visual>), as they are when the iterator is made */
public unsafe partial class UI_Composition_VisualCollection : IVectorOwner
{
    public VectorShim Vector => new(new AbiList<Microsoft.UI.Composition.Visual>(((IEnumerable<Microsoft.UI.Composition.Visual>)UnoObject!).ToList()),
        ("Windows.UI.Composition.Visual", Iids.UI_Composition_IVisual), "Windows.Foundation.Collections.IIterable`1<Windows.UI.Composition.Visual>");

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => Vector.ListInterfaces[1..];
    public int AddVectorChanged(IntPtr handler, long* token) { *token = Shim.Token(); return 0; }
    public int RemoveVectorChanged(long token) => 0;
}

/* IVectorChangedEventArgs */
sealed unsafe class VectorChangedArgs(int change, uint index) : ShimObject
{
    public static readonly Guid Iid = new("575933df-34fe-4480-af15-07691f3d5d9b");
    static readonly IntPtr vtbl = Make();
    static readonly (Guid, IntPtr, Func<object, bool>)[] table = [(Iid, vtbl, _ => true)];
    readonly int change = change;
    readonly uint index = index;

    public override string RuntimeClassName => "Windows.Foundation.Collections.IVectorChangedEventArgs";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static IntPtr Make()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(VectorChangedArgs), sizeof(IntPtr) * 8);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetChange;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetIndex;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetChange(IntPtr b, int* result) { *result = ((VectorChangedArgs)Ccw.Target(b)).change; return 0; }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetIndex(IntPtr b, uint* result) { *result = ((VectorChangedArgs)Ccw.Target(b)).index; return 0; }
}

sealed partial class CodeStateTrigger : Mux.StateTriggerBase;
