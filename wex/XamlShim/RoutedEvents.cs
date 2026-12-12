// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// UIElement.AddHandler and RemoveHandler: the application's handler is a WinRT delegate; Uno takes a .NET delegate of
// the event's own type (PointerEventHandler for PointerPressedEvent). The routed event's name comes from UIElement's
// public static XxxEvent properties, its handler type from the event Xxx; the .NET handler raises the application's
// delegate like the generated event accessors do (Events.Raise).

using System.Linq.Expressions;
using System.Reflection;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

static class RoutedEvents
{
    /* routed event -> (name, handler type) */
    static readonly Lazy<Dictionary<Mux.RoutedEvent, (string Name, Type Handler)>> known = new(() =>
    {
        var result = new Dictionary<Mux.RoutedEvent, (string, Type)>();
        foreach (var p in typeof(Mux.UIElement).GetProperties(BindingFlags.Public | BindingFlags.Static))
        {
            if (p.PropertyType != typeof(Mux.RoutedEvent) || !p.Name.EndsWith("Event", StringComparison.Ordinal)) continue;
            var name = p.Name[..^"Event".Length];
            if (p.GetValue(null) is Mux.RoutedEvent e &&
                typeof(Mux.UIElement).GetEvent(name, BindingFlags.Public | BindingFlags.Instance)?.EventHandlerType is { } type)
                result[e] = (name, type);
        }
        return result;
    });

    /* Native: the handler as the application passed it (to find it again in RemoveHandler); Invokable: its delegate
     * interface, AddRef'd while subscribed */
    sealed record Entry(Mux.UIElement Element, Mux.RoutedEvent Event, IntPtr Native, IntPtr Invokable, Delegate Handler);

    /* a boxed delegate (C++/WinRT's box_value(PointerEventHandler{...})): IReference<PointerEventHandler>, whose Value
     * (slot 6) is the delegate; null if handler is not one */
    static unsafe IntPtr? Unboxed(IntPtr handler, Guid iid)
    {
        var reference = PInterface.Iid("pinterface({61c17706-2d65-11e0-9ae8-d48564015472};delegate({" + iid.ToString("D") + "}))");
        if (Ccw.QueryInterface(handler, reference, out var r) < 0) return null;
        IntPtr value = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)r)[6])(r, &value);
        Ccw.ComRelease(r);
        if (hr < 0 || value == IntPtr.Zero) return null;
        /* the reference's value is the delegate's IUnknown or the delegate interface itself: ask for the interface */
        int q = Ccw.QueryInterface(value, iid, out var invokable);
        Ccw.ComRelease(value);
        return q >= 0 ? invokable : null;
    }

    /* Microsoft.UI.Xaml.Input.PointerEventHandler -> Iids.UI_Xaml_Input_PointerEventHandler */
    static Guid? DelegateIid(Type handler)
    {
        const string prefix = "Microsoft.UI.Xaml.";
        if (handler.FullName is not { } n || !n.StartsWith(prefix, StringComparison.Ordinal)) return null;
        return typeof(Iids).GetField("UI_Xaml_" + n[prefix.Length..].Replace('.', '_'), BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as Guid?;
    }
    static readonly List<Entry> entries = new();

    static readonly MethodInfo raise = typeof(Events).GetMethod("Raise", BindingFlags.NonPublic | BindingFlags.Static)!;

    public static int Add(UI_Xaml_UIElement shim, IntPtr routedEvent, IntPtr handler, bool handledEventsToo)
    {
        if (shim.UnoObject is not Mux.UIElement element || Boxing.Unbox(routedEvent) is not Mux.RoutedEvent e || handler == IntPtr.Zero)
            return unchecked((int)0x80070057);   /* E_INVALIDARG */
        if (!known.Value.TryGetValue(e, out var info))
        {
            Ccw.NotImplemented("UIElement.AddHandler of a routed event without a UIElement event");
            return unchecked((int)0x80004001);
        }
        /* the handler is an IInspectable (AddHandler's parameter is Object): its delegate interface (PointerEventHandler
         * for PointerPressedEvent) has Invoke at slot 3; slot 3 of the IInspectable itself is GetIids */
        if (DelegateIid(info.Handler) is not { } iid)
        {
            Ccw.NotImplemented($"UIElement.AddHandler({info.Name}): no IID for {info.Handler.FullName}");
            return unchecked((int)0x80004001);
        }
        if (Ccw.QueryInterface(handler, iid, out var invokable) < 0)
        {
            if (Unboxed(handler, iid) is not { } unboxed)
            {
                Ccw.Log($"UIElement.AddHandler({info.Name}): the handler is not a {info.Handler.Name}: E_INVALIDARG");
                return unchecked((int)0x80070057);
            }
            invokable = unboxed;
        }
        var parameters = info.Handler.GetMethod("Invoke")!.GetParameters().Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();
        var body = Expression.Call(raise, Expression.Constant(invokable), Expression.Constant(shim, typeof(ShimObject)), Expression.Constant(info.Name),
                                   Expression.Convert(parameters[0], typeof(object)), Expression.Convert(parameters[1], typeof(object)));
        var callback = Expression.Lambda(info.Handler, body, parameters).Compile();
        element.AddHandler(e, callback, handledEventsToo);
        lock (entries) entries.Add(new Entry(element, e, handler, invokable, callback));
        if (Ccw.Calls) Ccw.Log($"AddHandler {info.Name} on {element.GetType().Name} {(element as Mux.FrameworkElement)?.Name}, handled too {handledEventsToo}");
        return 0;
    }

    public static int Remove(UI_Xaml_UIElement shim, IntPtr routedEvent, IntPtr handler)
    {
        if (shim.UnoObject is not Mux.UIElement element || Boxing.Unbox(routedEvent) is not Mux.RoutedEvent e) return unchecked((int)0x80070057);
        Entry? found;
        lock (entries)
        {
            found = entries.FirstOrDefault(x => x.Element == element && x.Event == e && x.Native == handler);
            if (found != null) entries.Remove(found);
        }
        if (found == null) return 0;   /* as on Windows: removing a handler that is not there is no error */
        element.RemoveHandler(e, found.Handler);
        Ccw.ComRelease(found.Invokable);
        return 0;
    }
}

public partial class UI_Xaml_UIElement
{
    public int AddHandler(IntPtr routedEvent, IntPtr handler, byte handledEventsToo) => RoutedEvents.Add(this, routedEvent, handler, handledEventsToo != 0);
    public int RemoveHandler(IntPtr routedEvent, IntPtr handler) => RoutedEvents.Remove(this, routedEvent, handler);
}
