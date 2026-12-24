// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The generated default event accessors: add_X subscribes a delegate to the Uno object's event of the same name that
// invokes the application's handler (a WinRT delegate: Invoke is slot 3) with the sender and the arguments as
// IInspectable (their shims, or boxed values); remove_X takes it off again and releases the handler.
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

namespace XamlShim.Abi;

public static class Events
{
    sealed record Subscription(object Target, EventInfo Event, Delegate Handler, HeldHandler Native);

    static readonly ConcurrentDictionary<long, Subscription> subscriptions = new();
    static readonly MethodInfo raise = typeof(Events).GetMethod(nameof(Raise), BindingFlags.NonPublic | BindingFlags.Static)!;

    static readonly MethodInfo? ensureTemplate = typeof(Microsoft.UI.Xaml.Controls.Control).GetMethod("EnsureTemplate",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);

    public static unsafe int Add(object shim, string name, IntPtr handler, long* token)
    {
        /* the application's Application has no Uno object of its own: its events are those of Uno's running one */
        var target = ((ShimObject)shim).UnoObject ?? (shim is UI_Xaml_Application ? Microsoft.UI.Xaml.Application.Current : null);
        /* a statics interface (CompositionTarget.Rendering): the Uno class's static event of that name */
        var info = shim is ShimFactory factory ? ShimFactory.UnoTypeOf(factory.ClassName)?.GetEvent(name, BindingFlags.Public | BindingFlags.Static)
                                               : target?.GetType().GetEvent(name, BindingFlags.Public | BindingFlags.Instance);
        if ((target == null && shim is not ShimFactory) || info?.EventHandlerType is not { } type)
        {
            Ccw.NotImplemented($"{((ShimObject)shim).RuntimeClassName}.{name} event (no Uno event)");
            *token = 0;
            return unchecked((int)0x80004001);
        }
        int count = type.GetMethod("Invoke")!.GetParameters().Length;
        if (count != 2)
        {
            Ccw.NotImplemented($"{((ShimObject)shim).RuntimeClassName}.{name} event ({count} parameters)");
            *token = 0;
            return unchecked((int)0x80004001);
        }
        var held = new HeldHandler(handler);
        var callback = Callback(type, held, (ShimObject)shim, name);
        info.AddEventHandler(target, callback);
        *token = Shim.Token();
        subscriptions[*token] = new Subscription(target, info, callback, held);
        return 0;
    }

    /* a delegate of an Uno event's type: (sender, args) => Raise(held, shim, name, sender, args) */
    internal static Delegate Callback(Type type, HeldHandler held, ShimObject shim, string name)
    {
        var parameters = type.GetMethod("Invoke")!.GetParameters().Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();
        var body = Expression.Call(raise, Expression.Constant(held), Expression.Constant(shim, typeof(ShimObject)), Expression.Constant(name),
                                   Expression.Convert(parameters[0], typeof(object)), Expression.Convert(parameters[1], typeof(object)));
        return Expression.Lambda(type, body, parameters).Compile();
    }

    public static int Remove(object shim, string name, long token)
    {
        if (subscriptions.TryRemove(token, out var s))
        {
            s.Event.RemoveEventHandler(s.Target, s.Handler);
            s.Native.Remove();
        }
        return 0;
    }

    /* the sender is the element's shim (its outer object when the application derived from it) */
    static void Raise(HeldHandler held, ShimObject owner, string name, object? sender, object? args)
    {
        IntPtr s = IntPtr.Zero, a = IntPtr.Zero, handler = IntPtr.Zero;
        /* a dialog closed by its operation's Cancel: Windows raises no Closing (DialogShow.cs) */
        if (name == "Closing" && sender != null && sender == DialogOperation.Canceling) return;
        try
        {
            /* Windows raises Loaded on the tick after the layout, so a control has its template's parts in the handler; Uno raises
             * it before the first measure (the Calculator's new equation row could not focus its text box) */
            if (name == "Loaded" && sender is Microsoft.UI.Xaml.Controls.Control { Visibility: Microsoft.UI.Xaml.Visibility.Visible } control)
            {
                /* its resource references (the style of an element of a data template) and style first, which have the template */
                if (control.Template == null) Uno.UI.Xaml.BindingHelper.UpdateResourceBindings(control);
                if (ensureTemplate != null) ensureTemplate.Invoke(control, null);
                else control.ApplyTemplate();
            }
            s = sender != null && (sender == owner.UnoObject || owner is UI_Xaml_Application) ? Ccw.Get(owner) : Boxing.Box(sender);
            /* Uno's placeholder for "no arguments" (EventHandler<Object>: FlyoutBase.Opened and Closed) is null in WinRT */
            a = args == EventArgs.Empty ? IntPtr.Zero : Boxing.Box(args);
            if ((handler = held.Take()) == IntPtr.Zero) return;       /* removed by another handler of this event */
            if (Ccw.Calls) Ccw.Log($"raising {owner.RuntimeClassName} {(owner.UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name}.{name}");
            int hr = Shim.Invoke(handler, s, a);
            if (Ccw.Calls) Ccw.Log($"raised {owner.RuntimeClassName} {(owner.UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name}.{name}: {hr:x8}");
            if (hr < 0)
            {
                Ccw.Log($"event handler returned {hr:x8} ({owner.RuntimeClassName} {(owner.UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name}.{name})");
                if (args is Microsoft.UI.Xaml.DataContextChangedEventArgs dc)
                {
                    int q = Ccw.QueryInterface(s, Iids.UI_Xaml_IFrameworkElement, out var fe);
                    if (q >= 0) Ccw.ComRelease(fe);
                    Ccw.Log($"  sender {s:x} args {a:x} QI(IFrameworkElement) {q:x8}");
                }
                if (args is Microsoft.UI.Xaml.DataContextChangedEventArgs dcn && dcn.NewValue is NativeObject nobj)
                    unsafe
                    {
                        IntPtr h = IntPtr.Zero;
                        int hn = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)nobj.Pointer)[4])(nobj.Pointer, &h);
                        Ccw.Log($"  NewValue pointer {nobj.Pointer:x} class {(hn >= 0 ? HString.Read(h) : hn.ToString("x8", System.Globalization.CultureInfo.InvariantCulture))}");
                    }
                if (args is Microsoft.UI.Xaml.DataContextChangedEventArgs dc2)
                    Ccw.Log($"  DataContext of {sender?.GetType().Name} {(sender as Microsoft.UI.Xaml.FrameworkElement)?.Name}: new {dc2.NewValue?.GetType().FullName ?? "null"} {dc2.NewValue}");
            }
        }
        catch (Exception e)
        {
            Ccw.Log($"event raise failed ({owner.RuntimeClassName} {(owner.UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name}.{name}, args {args?.GetType().Name ?? "null"}): {e}");
        }
        finally
        {
            if (handler != IntPtr.Zero) Ccw.ComRelease(handler);
            if (s != IntPtr.Zero) Ccw.ComRelease(s);
            if (a != IntPtr.Zero) Ccw.ComRelease(a);
        }
    }
}
