// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Mutable setters: a Setter with x:Name or x:ConnectionId (the target of an x:Bind) keeps a writable Value after its
// style is sealed, and a new value reaches the elements that use the style (microsoft-ui-xaml, MIT: CSetter::SetValue
// allows Setter.Value when m_isValueMutable, which StyleCustomWriter sets for x:Name and x:ConnectionId setters;
// CStyle::SubscribeToMutableSetters updates the style's elements). Every other change of a sealed setter fails.
// Uno has the flag (MakeSetterMutable) but does not reapply the style: done here, under the component that connected
// the setter.

using System.Runtime.CompilerServices;
using Uno.UI.Helpers.Xaml;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

static class MutableSetters
{
    static readonly ConditionalWeakTable<Mux.Setter, WeakReference<Mux.FrameworkElement>> hosts = new();

    static readonly ConditionalWeakTable<Mux.Setter, object> mutable = new();

    public static void Add(Mux.Setter setter, Mux.FrameworkElement? host)
    {
        setter.MakeSetterMutable();
        mutable.AddOrUpdate(setter, true);
        if (host != null) hosts.AddOrUpdate(setter, new WeakReference<Mux.FrameworkElement>(host));
    }

    public static bool IsMutable(Mux.Setter setter) => mutable.TryGetValue(setter, out _);

    /* after a new value: the elements under the setter's component whose style (or a style it is based on) holds it
     * get the style again */
    public static void Reapply(Mux.Setter setter)
    {
        if (!hosts.TryGetValue(setter, out var weak) || !weak.TryGetTarget(out var host)) return;
        int count = 0;
        var pending = new Stack<Mux.DependencyObject>();
        pending.Push(host);
        while (pending.Count > 0)
        {
            var d = pending.Pop();
            if (d is Mux.FrameworkElement fe && fe.Style is { } style && Holds(style, setter))
            {
                fe.Style = null;
                fe.Style = style;
                count++;
            }
            for (int i = Mux.Media.VisualTreeHelper.GetChildrenCount(d) - 1; i >= 0; i--)
                pending.Push(Mux.Media.VisualTreeHelper.GetChild(d, i));
        }
        if (Ccw.Calls) Ccw.Log($"mutable setter: style reapplied to {count} element(s)");
    }

    static bool Holds(Mux.Style? style, Mux.Setter setter)
    {
        for (; style != null; style = style.BasedOn)
            if (style.Setters.Contains(setter)) return true;
        return false;
    }
}

public partial class UI_Xaml_Setter
{
    /* Value of a sealed setter: only a mutable one (Uno throws for the others: E_ACCESSDENIED like Windows) */
    public int put_Value(IntPtr value)
    {
        var setter = (Mux.Setter)UnoObject!;
        if (setter.IsSealed && !MutableSetters.IsMutable(setter))
        {
            Ccw.Log("Setter.Value of a sealed setter: E_ACCESSDENIED");
            return unchecked((int)0x80070005);
        }
        setter.Value = Boxing.Unbox(value);
        if (setter.IsSealed) MutableSetters.Reapply(setter);
        return 0;
    }

    /* Property and Target of a sealed setter, mutable or not: E_ACCESSDENIED (Uno throws) */
    public int put_Property(IntPtr value)
    {
        var setter = (Mux.Setter)UnoObject!;
        if (setter.IsSealed) { Ccw.Log("Setter.Property of a sealed setter: E_ACCESSDENIED"); return unchecked((int)0x80070005); }
        setter.Property = (Mux.DependencyProperty?)Boxing.Unbox(value);
        return 0;
    }

    public int put_Target(IntPtr value)
    {
        var setter = (Mux.Setter)UnoObject!;
        if (setter.IsSealed) { Ccw.Log("Setter.Target of a sealed setter: E_ACCESSDENIED"); return unchecked((int)0x80070005); }
        setter.Target = (Mux.TargetPropertyPath?)Boxing.Unbox(value);
        return 0;
    }
}
