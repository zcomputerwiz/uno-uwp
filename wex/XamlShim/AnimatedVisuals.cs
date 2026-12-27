// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Animated drawings of an application's own (LottieGen's classes) for WinUI 2's AnimatedIcon and AnimatedVisualPlayer: the application's object makes
// the drawing with the compositor it is given, out of the shim's composition objects, so that its root is a visual of Uno's.
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Muc = Microsoft.UI.Composition;
using MuxControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

public unsafe partial class Microsoft_UI_Xaml_Controls_AnimatedIcon
{
    int IMicrosoft_UI_Xaml_Controls_IAnimatedIcon_Abi.put_Source(IntPtr value)
    {
        ((MuxControls.AnimatedIcon)UnoObject!).Source = (MuxControls.IAnimatedVisualSource2?)NativeVisualSource.Of(value);
        return 0;
    }

    int IMicrosoft_UI_Xaml_Controls_IAnimatedIcon_Abi.get_Source(IntPtr* result) =>
        NativeVisualSource.Give(((MuxControls.AnimatedIcon)UnoObject!).Source, Iids.Microsoft_UI_Xaml_Controls_IAnimatedVisualSource2, result);
}

public unsafe partial class Microsoft_UI_Xaml_Controls_AnimatedVisualPlayer
{
    int IMicrosoft_UI_Xaml_Controls_IAnimatedVisualPlayer_Abi.put_Source(IntPtr value)
    {
        ((MuxControls.AnimatedVisualPlayer)UnoObject!).Source = (MuxControls.IAnimatedVisualSource?)NativeVisualSource.Of(value);
        return 0;
    }

    int IMicrosoft_UI_Xaml_Controls_IAnimatedVisualPlayer_Abi.get_Source(IntPtr* result) =>
        NativeVisualSource.Give(((MuxControls.AnimatedVisualPlayer)UnoObject!).Source, Iids.Microsoft_UI_Xaml_Controls_IAnimatedVisualSource, result);

    int IMicrosoft_UI_Xaml_Controls_IAnimatedVisualPlayer_Abi.get_Duration(long* result)
    {
        *result = ((MuxControls.AnimatedVisualPlayer)UnoObject!).Duration.Ticks;
        return 0;
    }
}

/* the application's IAnimatedVisualSource, for Uno; its markers and colours when it has them (IAnimatedVisualSource2) */
sealed unsafe class NativeVisualSource : MuxControls.IAnimatedVisualSource2, IDisposable
{
    static readonly string markers = "pinterface({02b51929-c1c4-4a7e-8940-0312b5c18500};string;f8)";
    static readonly Guid IID_IIterableMarkers = PInterface.Iid($"pinterface({{faa585ea-6214-4217-afda-7f46de5869b3}};{markers})");

    IntPtr source;                         /* IAnimatedVisualSource */
    IntPtr second;                         /* IAnimatedVisualSource2, or zero */
    IReadOnlyDictionary<string, double>? places;

    NativeVisualSource(IntPtr given) { source = given; if (Ccw.QueryInterface(given, Iids.Microsoft_UI_Xaml_Controls_IAnimatedVisualSource2, out second) < 0) second = IntPtr.Zero; }

    ~NativeVisualSource() => Release();

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    void Release()
    {
        if (source != IntPtr.Zero) Ccw.ComRelease(source);
        if (second != IntPtr.Zero) Ccw.ComRelease(second);
        source = second = IntPtr.Zero;
    }

    /* over an object of the application's, or null when it is no such drawing */
    internal static NativeVisualSource? Over(IntPtr native) =>
        Ccw.QueryInterface(native, Iids.Microsoft_UI_Xaml_Controls_IAnimatedVisualSource, out var given) >= 0 ? new NativeVisualSource(given) : null;

    /* what a property of this type gets: one of Uno's own drawings, or the application's */
    internal static object? Of(IntPtr value)
    {
        if (value == IntPtr.Zero) return null;
        if (Shim.UnoOf(value) is MuxControls.IAnimatedVisualSource own) return own;
        return Over(value) ?? throw new InvalidCastException("the source of an animated icon or player is no IAnimatedVisualSource");
    }

    internal static int Give(object? value, Guid iid, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (value is NativeVisualSource native) return Ccw.QueryInterface(native.source, iid, out *result);
        if (value is NativeStandInObject && NativeControls.NativeOf(value) is var own and not 0) return Ccw.QueryInterface(own, iid, out *result);
        if (value != null) *result = Boxing.BoxAs(value, iid);
        return 0;
    }

    public MuxControls.IAnimatedVisual? TryCreateAnimatedVisual(Muc.Compositor compositor, out object? diagnostics)
    {
        diagnostics = null;
        IntPtr given = Boxing.BoxAs(compositor, Iids.UI_Composition_ICompositor), says = IntPtr.Zero, visual = IntPtr.Zero;
        try
        {
            int hr = Microsoft_UI_Xaml_Controls_IAnimatedVisualSource_Call.TryCreateAnimatedVisual(source, given, &says, &visual);
            if (hr >= 0 && visual != IntPtr.Zero) return NativeAnimatedVisual.Of(visual);
            Ccw.Log($"an animated drawing of the application was not made: {hr:x8}");
            return null;
        }
        finally
        {
            Ccw.ComRelease(given);
            if (says != IntPtr.Zero) Ccw.ComRelease(says);
        }
    }

    /* by name, where in the animation (0 to 1) a state of an icon begins and ends */
    public IReadOnlyDictionary<string, double> Markers => places ??= Read();

    Dictionary<string, double> Read()
    {
        var all = new Dictionary<string, double>();
        if (second == IntPtr.Zero) return all;
        IntPtr map = IntPtr.Zero, iterator = IntPtr.Zero;
        Marshal.ThrowExceptionForHR(Microsoft_UI_Xaml_Controls_IAnimatedVisualSource2_Call.get_Markers(second, &map));
        if (map == IntPtr.Zero) return all;
        try
        {
            Marshal.ThrowExceptionForHR(Ccw.QueryInterface(map, IID_IIterableMarkers, out var iterable));
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)iterable)[6])(iterable, &iterator));
            Ccw.ComRelease(iterable);
            var v = *(IntPtr**)iterator;
            byte more;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)v[7])(iterator, &more));
            while (more != 0)
            {
                IntPtr pair, key;
                double place;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)v[6])(iterator, &pair));
                var p = *(IntPtr**)pair;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)p[6])(pair, &key));
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, double*, int>)p[7])(pair, &place));
                all[HString.Read(key)] = place;
                HString.Delete(key);
                Ccw.ComRelease(pair);
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)v[8])(iterator, &more));
            }
            return all;
        }
        finally
        {
            if (iterator != IntPtr.Zero) Ccw.ComRelease(iterator);
            Ccw.ComRelease(map);
        }
    }

    public void SetColorProperty(string propertyName, Windows.UI.Color value)
    {
        if (second == IntPtr.Zero) return;
        var name = HString.Create(propertyName);
        try { Marshal.ThrowExceptionForHR(Microsoft_UI_Xaml_Controls_IAnimatedVisualSource2_Call.SetColorProperty(second, name, (UI_Color)StructConvert.ToAbi(value, typeof(UI_Color)))); }
        finally { HString.Delete(name); }
    }
}

/* An application's drawing that a page makes as an element (<AnimatedVisualPlayer><my:Sparkle/></AnimatedVisualPlayer>, <AnimatedIcon.Source>): as for a
 * command (NativeCommands.cs) Uno's property takes only its own interface, so every stand-in of a class that is no element has it. One that is no
 * drawing shows nothing, and the log says so. Without it the page ended with an error, and the whole control on it was missing. */
public static class NativeDrawings
{
    static readonly ConditionalWeakTable<object, IReadOnlyDictionary<string, double>> markers = new();
    static readonly IReadOnlyDictionary<string, double> none = new Dictionary<string, double>();

    /* the drawing of a stand-in for one call: not kept, because the application's object holds the stand-in */
    static NativeVisualSource? Of(object self)
    {
        var native = NativeControls.NativeOf(self);
        if (native != IntPtr.Zero && NativeVisualSource.Over(native) is { } source) return source;
        Ccw.Log($"{self.GetType().FullName}: used as an animated drawing, {(native == IntPtr.Zero ? "no native object" : "but it is none")}");
        return null;
    }

    public static MuxControls.IAnimatedVisual? TryCreateAnimatedVisual(object self, Muc.Compositor compositor, out object? diagnostics)
    {
        diagnostics = null;
        using var source = Of(self);
        return source?.TryCreateAnimatedVisual(compositor, out diagnostics);
    }

    public static IReadOnlyDictionary<string, double> Markers(object self)
    {
        if (markers.TryGetValue(self, out var known)) return known;
        using var source = Of(self);
        if (source == null) return none;
        var all = source.Markers;
        markers.AddOrUpdate(self, all);
        return all;
    }

    public static void SetColorProperty(object self, string propertyName, Windows.UI.Color value)
    {
        using var source = Of(self);
        source?.SetColorProperty(propertyName, value);
    }

    /* IAnimatedVisualSource2 on the type of a stand-in, under names of its own */
    internal static void Define(TypeBuilder builder)
    {
        builder.AddInterfaceImplementation(typeof(MuxControls.IAnimatedVisualSource2));
        foreach (var (of, helper) in new[] { (typeof(MuxControls.IAnimatedVisualSource).GetMethod("TryCreateAnimatedVisual")!, nameof(TryCreateAnimatedVisual)),
                                             (typeof(MuxControls.IAnimatedVisualSource2).GetMethod("get_Markers")!, nameof(Markers)),
                                             (typeof(MuxControls.IAnimatedVisualSource2).GetMethod("SetColorProperty")!, nameof(SetColorProperty)) })
        {
            var types = Array.ConvertAll(of.GetParameters(), p => p.ParameterType);
            var m = builder.DefineMethod("IAnimatedVisualSource." + of.Name, MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final |
                                         MethodAttributes.HideBySig | MethodAttributes.NewSlot, of.ReturnType, types);
            var il = m.GetILGenerator();
            for (int i = 0; i <= types.Length; i++) il.Emit(OpCodes.Ldarg, (short)i);
            il.Emit(OpCodes.Call, typeof(NativeDrawings).GetMethod(helper)!);
            il.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(m, of);
        }
    }
}

/* the application's IAnimatedVisual: a visual, its size and how long it plays */
sealed unsafe class NativeAnimatedVisual : MuxControls.IAnimatedVisual
{
    IntPtr visual;

    public Muc.Visual RootVisual { get; }
    public System.Numerics.Vector2 Size { get; }
    public TimeSpan Duration { get; }

    NativeAnimatedVisual(IntPtr given, Muc.Visual root)
    {
        (visual, RootVisual) = (given, root);
        System.Numerics.Vector2 size;
        long ticks;
        Marshal.ThrowExceptionForHR(Microsoft_UI_Xaml_Controls_IAnimatedVisual_Call.get_Size(given, &size));
        Marshal.ThrowExceptionForHR(Microsoft_UI_Xaml_Controls_IAnimatedVisual_Call.get_Duration(given, &ticks));
        (Size, Duration) = (size, TimeSpan.FromTicks(ticks));
    }

    /* takes the reference on given */
    internal static NativeAnimatedVisual? Of(IntPtr given)
    {
        IntPtr root;
        int hr = Microsoft_UI_Xaml_Controls_IAnimatedVisual_Call.get_RootVisual(given, &root);
        var uno = hr >= 0 ? Shim.UnoOf(root) as Muc.Visual : null;
        if (hr >= 0 && root != IntPtr.Zero) Ccw.ComRelease(root);
        if (uno != null) return new NativeAnimatedVisual(given, uno);
        Ccw.Log($"an animated drawing of the application has no visual of this compositor: {hr:x8}");
        Ccw.ComRelease(given);
        return null;
    }

    /* IClosable: the drawing's animations and visuals are let go */
    public void Dispose()
    {
        var given = Interlocked.Exchange(ref visual, IntPtr.Zero);
        if (given == IntPtr.Zero) return;
        if (Ccw.QueryInterface(given, Iids.Foundation_IClosable, out var closable) >= 0)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr**)closable)[6])(closable);
            Ccw.ComRelease(closable);
        }
        Ccw.ComRelease(given);
    }
}
