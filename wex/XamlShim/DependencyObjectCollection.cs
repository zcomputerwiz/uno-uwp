// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* Windows.UI.Xaml.DependencyObjectCollection, which applications derive from (the behaviours of XAML Behaviors): a
 * DependencyObject with IVector<DependencyObject>, IIterable and IObservableVector over Uno's. And a plain Uno state trigger
 * behind one that an application derives from StateTriggerBase in code (Uno's base is abstract). */
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_DependencyObjectCollection : IVectorOwner
{
    VectorShim? vector;

    public VectorShim Vector => vector ??= new VectorShim(new AbiList<Mux.DependencyObject>((Mux.DependencyObjectCollection)UnoObject!),
        ("Windows.UI.Xaml.DependencyObject", Iids.UI_Xaml_IDependencyObject), "Windows.UI.Xaml.DependencyObjectCollection");

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => Vector.CustomInterfaces;
}

sealed partial class CodeStateTrigger : Mux.StateTriggerBase;
