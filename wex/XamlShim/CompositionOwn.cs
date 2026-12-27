// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Composition classes Uno does not have. The generated members read and write the properties of the object behind a shim by name
// (Reflect), so a plain object with those properties serves them:
//   DropShadow             keeps its values and is not drawn; an animation of it is accepted and does nothing
//   CompositionEffectFactory and CompositionEffectBrush   of an effect that Uno does not draw (NativeEffects.cs): the brush is a transparent one
//                          that keeps its source parameters
//   ImplicitAnimationCollection   kept with its object; the animations do not start by themselves
//   CompositionAnimationGroup, CompositionAnimation.Target and StartAnimationGroup   real: the group's animations are started on the
//                          object, each on the property its Target names
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

/* the members every composition object has */
public abstract class OwnCompositionObject(Muc.Compositor compositor)
{
    public Muc.Compositor Compositor { get; } = compositor;
    Muc.CompositionPropertySet? properties;
    public Muc.CompositionPropertySet Properties => properties ??= Compositor.CreatePropertySet();
    public string Comment { get; set; } = "";
    public void StartAnimation(string propertyName, Muc.CompositionAnimation animation) { }
    public void StopAnimation(string propertyName) { }
}

public sealed class OwnDropShadow(Muc.Compositor compositor) : OwnCompositionObject(compositor)
{
    /* Windows' defaults, as documented */
    public float BlurRadius { get; set; } = 9;
    public Windows.UI.Color Color { get; set; } = Windows.UI.Color.FromArgb(255, 0, 0, 0);
    public Muc.CompositionBrush? Mask { get; set; }
    public System.Numerics.Vector3 Offset { get; set; }
    public float Opacity { get; set; } = 1;
    public int SourcePolicy { get; set; }
}

public sealed class OwnAnimationGroup(Muc.Compositor compositor) : OwnCompositionObject(compositor)
{
    internal readonly List<Muc.CompositionAnimation> Animations = [];
    public int Count => Animations.Count;
    public void Add(Muc.CompositionAnimation value) => Animations.Add(value);
    public void Remove(Muc.CompositionAnimation value) => Animations.Remove(value);
    public void RemoveAll() => Animations.Clear();
}

public unsafe partial class UI_Composition_Compositor
{
    static int Give<T>(object uno, Guid iid, IntPtr* result) where T : ShimObject, new()
    {
        var shim = Ccw.Wrap(uno, () => new T { UnoObject = uno });
        *result = Ccw.Get(shim, iid);
        return 0;
    }

    int IUI_Composition_ICompositor2_Abi.CreateDropShadow(IntPtr* result)
    {
        Ccw.Log("DropShadow: kept, not drawn");
        return Give<UI_Composition_DropShadow>(new OwnDropShadow((Muc.Compositor)UnoObject!), Iids.UI_Composition_IDropShadow, result);
    }

    int IUI_Composition_ICompositor2_Abi.CreateAnimationGroup(IntPtr* result) =>
        Give<UI_Composition_CompositionAnimationGroup>(new OwnAnimationGroup((Muc.Compositor)UnoObject!), Iids.UI_Composition_ICompositionAnimationGroup, result);
}

public unsafe partial class UI_Composition_SpriteVisual
{
    object? shadow;

    int IUI_Composition_ISpriteVisual2_Abi.get_Shadow(IntPtr* result)
    {
        *result = shadow == null ? IntPtr.Zero : Boxing.BoxAs(shadow, Iids.UI_Composition_ICompositionShadow);
        return 0;
    }

    int IUI_Composition_ISpriteVisual2_Abi.put_Shadow(IntPtr value) { shadow = Shim.UnoOf(value); return 0; }
}

public unsafe partial class UI_Composition_CompositionAnimation
{
    static readonly ConditionalWeakTable<object, string> targets = new();
    internal static string TargetOf(object animation) => targets.TryGetValue(animation, out var t) ? t : "";

    int IUI_Composition_ICompositionAnimation2_Abi.get_Target(IntPtr* result) { *result = HString.Create(TargetOf(UnoObject!)); return 0; }
    int IUI_Composition_ICompositionAnimation2_Abi.put_Target(IntPtr value)
    {
        var target = HString.Read(value);
        targets.AddOrUpdate(UnoObject!, target);
        /* UIElement.StartAnimation of Uno's reads its own */
        if (UnoObject is Muc.CompositionAnimation animation) animation.Target = target;
        return 0;
    }

    int IUI_Composition_ICompositionAnimation_Abi.SetReferenceParameter(IntPtr key, IntPtr compositionObject)
    {
        if (Boxing.Unbox(compositionObject) is not Muc.CompositionObject source) return unchecked((int)0x80070057);
        ElementPlaces.Refer((Muc.CompositionAnimation)UnoObject!, HString.Read(key), source);
        return 0;
    }

    /* Uno's method of this name does nothing, and the expression then names something unknown. An element of XAML is read by its place and size. */
    int IUI_Composition_ICompositionAnimation4_Abi.SetExpressionReferenceParameter(IntPtr parameterName, IntPtr source)
    {
        var name = HString.Read(parameterName);
        var animation = (Muc.CompositionAnimation)UnoObject!;
        switch (Boxing.Unbox(source))
        {
            case Muc.CompositionObject composition: ElementPlaces.Refer(animation, name, composition); return 0;
            case Microsoft.UI.Xaml.UIElement element: animation.SetReferenceParameter(name, ElementInExpressions.Of(element)); return 0;
            case var other: Ccw.Log($"SetExpressionReferenceParameter {name}: {other?.GetType().Name ?? "null"} is left out"); return 0;
        }
    }

    /* An expression that Uno's parser does not take is left out: the application, which may start it in a control's constructor, goes on. Whether that was why. */
    internal static bool LeftOut(object? animation, string target, Exception e)
    {
        var why = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
        if (animation is not Muc.ExpressionAnimation expression || why is not (ArgumentException or NotSupportedException or NotImplementedException or InvalidCastException)) return false;
        Ccw.Log($"StartAnimation {target} \"{expression.Expression}\": left out, {why.Message.Split('\n')[0]}");
        return true;
    }
}

public unsafe partial class UI_Composition_CompositionObject
{
    /* the animations of a group, or the one animation: with the property each of them names */
    static List<(Muc.CompositionAnimation Animation, string Target)> Members(IntPtr value) =>
        (Shim.UnoOf(value) switch
        {
            OwnAnimationGroup g => g.Animations,
            Muc.CompositionAnimation a => [a],
            _ => throw new ArgumentException("not an animation of this compositor"),
        }).Select(a => (a, UI_Composition_CompositionAnimation.TargetOf(a))).ToList();

    int IUI_Composition_ICompositionObject2_Abi.StartAnimationGroup(IntPtr value)
    {
        foreach (var (animation, target) in Members(value))
        {
            if (target.Length == 0) return unchecked((int)0x80070057);
            /* a property Uno cannot animate: the others still run */
            try { Start(target, animation); }
            catch (Exception e) { Ccw.Log($"StartAnimationGroup: {UnoObject?.GetType().Name}.{target}: {e.Message.Split('\n')[0]}"); }
        }
        return 0;
    }

    int IUI_Composition_ICompositionObject2_Abi.StopAnimationGroup(IntPtr value)
    {
        foreach (var (_, target) in Members(value))
            if (target.Length > 0) (UnoObject as Muc.CompositionObject)?.StopAnimation(target);
        return 0;
    }
}

public sealed class OwnEffectFactory(Muc.Compositor compositor) : OwnCompositionObject(compositor)
{
    public int LoadStatus => 0;            /* Success */
    public int ExtendedError => 0;
}

public unsafe partial class UI_Composition_Compositor
{
    static readonly Guid blend = new("81c5b77b-13f8-4cdd-ad20-c890547ac65d");

    int EffectFactory(IntPtr effect, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (effect == IntPtr.Zero) return unchecked((int)0x80070057);
        try
        {
            /* A blend is not given to Uno: with a backdrop brush as one of its sources (a grain over a card) it covers what lies under it, the card's
             * picture, instead of taking it in. */
            if (NativeEffect.Of(effect) is { } described && described.GetEffectId() != blend)
            {
                *result = Boxing.BoxAs(((Muc.Compositor)UnoObject!).CreateEffectFactory(described), Iids.UI_Composition_ICompositionEffectFactory);
                if (Ccw.Calls) Ccw.Log($"effect: {described.GetEffectId()}, {described.GetSourceCount()} sources");
                return 0;
            }
        }
        catch (Exception e) { Ccw.Log($"effect: {e.Message.Split('\n')[0]}"); }
        Ccw.Log("effect: accepted, not drawn");
        return Give<UI_Composition_CompositionEffectFactory>(new OwnEffectFactory((Muc.Compositor)UnoObject!), Iids.UI_Composition_ICompositionEffectFactory, result);
    }

    int IUI_Composition_ICompositor_Abi.CreateEffectFactory(IntPtr graphicsEffect, IntPtr* result) => EffectFactory(graphicsEffect, result);
    int IUI_Composition_ICompositor_Abi.CreateEffectFactoryWithProperties(IntPtr graphicsEffect, IntPtr animatableProperties, IntPtr* result) => EffectFactory(graphicsEffect, result);
}

public unsafe partial class UI_Composition_CompositionEffectFactory
{
    int IUI_Composition_ICompositionEffectFactory_Abi.CreateBrush(IntPtr* result)
    {
        if (UnoObject is Muc.CompositionEffectFactory drawn)
        {
            var own = drawn.CreateBrush();
            EffectValues.Own(own);
            *result = Boxing.BoxAs(own, Iids.UI_Composition_ICompositionEffectBrush);
            return 0;
        }
        /* a brush of Uno's, so that a visual takes it */
        var brush = ((OwnEffectFactory)UnoObject!).Compositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        var shim = Ccw.Wrap(brush, () => new UI_Composition_CompositionEffectBrush { UnoObject = brush });
        *result = Ccw.Get(shim, Iids.UI_Composition_ICompositionEffectBrush);
        return 0;
    }

    int IUI_Composition_ICompositionEffectFactory_Abi.get_ExtendedError(int* result) { *result = 0; return 0; }
    int IUI_Composition_ICompositionEffectFactory_Abi.get_LoadStatus(int* result) { *result = 0; return 0; }
}

public unsafe partial class UI_Composition_CompositionEffectBrush
{
    readonly Dictionary<string, object?> sources = new();

    int IUI_Composition_ICompositionEffectBrush_Abi.GetSourceParameter(IntPtr name, IntPtr* result)
    {
        *result = sources.TryGetValue(HString.Read(name), out var v) && v != null ? Boxing.BoxAs(v, Iids.UI_Composition_ICompositionBrush) : IntPtr.Zero;
        return 0;
    }

    int IUI_Composition_ICompositionEffectBrush_Abi.SetSourceParameter(IntPtr name, IntPtr source)
    {
        var (place, brush) = (HString.Read(name), Shim.UnoOf(source));
        sources[place] = brush;
        if (UnoObject is Muc.CompositionEffectBrush drawn && brush is Muc.CompositionBrush filled) drawn.SetSourceParameter(place, filled);
        return 0;
    }
}

public unsafe partial class UI_Composition_CompositionObject
{
    /* an animation of a property that nothing here knows is left out, and the application goes on */
    /* an animation of a visual without a window has no frames in Uno; it has to end all the same (WaitingAnimations) */
    void Start(string property, Muc.CompositionAnimation animation)
    {
        if (UnoObject is not Muc.CompositionObject o) return;
        if (Ccw.Calls && animation is Muc.ExpressionAnimation formula) Ccw.Log($"formula {o.GetType().Name}.{property} = {formula.Expression}");
        using var target = OwnTarget.Name(animation, o, property);
        /* a value of an effect; a property that Uno does not animate (Expressions.cs) */
        if (o is Muc.CompositionEffectBrush brush && EffectValues.Start(brush, property, animation) || AnimatedProperties.Start(o, property, animation)) return;
        o.StartAnimation(property, animation);
        Microsoft.UI.Xaml.Media.WaitingAnimations.Add(animation, o);
        AnimationFrames.Drive(animation, o);
    }

    int IFoundation_IClosable_Abi.Close() { (UnoObject as IDisposable)?.Dispose(); return 0; }

    int IUI_Composition_ICompositionObject_Abi.StartAnimation(IntPtr propertyName, IntPtr animation)
    {
        var name = HString.Read(propertyName);
        if (Shim.UnoOf(animation) is not Muc.CompositionAnimation a) return unchecked((int)0x80070057);
        try
        {
            Start(name, a);
        }
        catch (Exception e)
        {
            Ccw.Log($"StartAnimation: {UnoObject?.GetType().Name}.{name}: {e.Message.Split('\n')[0]}");
        }
        return 0;
    }

    int IUI_Composition_ICompositionObject_Abi.StopAnimation(IntPtr propertyName)
    {
        if (UnoObject is not Muc.CompositionObject o) return 0;     /* one of ours: nothing runs */
        var name = HString.Read(propertyName);
        o.StopAnimation(name);
        AnimatedProperties.Stop(o, name);
        if (o is Muc.CompositionEffectBrush brush) EffectValues.Stop(brush, name);
        return 0;
    }
}

public sealed class OwnImplicitAnimations(Muc.Compositor compositor) : OwnCompositionObject(compositor)
{
    internal readonly Dictionary<string, object> Animations = new();
}

public unsafe partial class UI_Composition_Compositor
{
    int IUI_Composition_ICompositor2_Abi.CreateImplicitAnimationCollection(IntPtr* result)
    {
        Ccw.Log("ImplicitAnimationCollection: kept, not run");
        return Give<UI_Composition_ImplicitAnimationCollection>(new OwnImplicitAnimations((Muc.Compositor)UnoObject!), Iids.UI_Composition_IImplicitAnimationCollection, result);
    }
}

public unsafe partial class UI_Composition_CompositionObject
{
    static readonly ConditionalWeakTable<object, OwnImplicitAnimations> implicitAnimations = new();

    int IUI_Composition_ICompositionObject2_Abi.get_ImplicitAnimations(IntPtr* result)
    {
        *result = implicitAnimations.TryGetValue(UnoObject!, out var v) ? Boxing.BoxAs(v, Iids.UI_Composition_IImplicitAnimationCollection) : IntPtr.Zero;
        return 0;
    }

    int IUI_Composition_ICompositionObject2_Abi.put_ImplicitAnimations(IntPtr value)
    {
        if (Shim.UnoOf(value) is OwnImplicitAnimations v) implicitAnimations.AddOrUpdate(UnoObject!, v);
        else implicitAnimations.Remove(UnoObject!);
        return 0;
    }
}

/* IMap<String, ICompositionAnimationBase> */
public unsafe partial class UI_Composition_ImplicitAnimationCollection
{
    static readonly IntPtr mapVtbl = MakeMap();
    internal static readonly Guid MapIid = PInterface.Iid($"pinterface({{3c2925fe-8519-45c1-aa79-197b6718c1c1}};string;{Iids.UI_Composition_ICompositionAnimationBase:B})");
    static readonly (Guid, IntPtr, Func<object, bool>)[] table = [(MapIid, mapVtbl, _ => true)];
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static Dictionary<string, object> Map(IntPtr block) => ((OwnImplicitAnimations)((ShimObject)Ccw.Target(block)).UnoObject!).Animations;

    static int Run(string what, Func<int> body)
    {
        if (Ccw.Calls) Ccw.Log("call ImplicitAnimationCollection " + what);
        try { return body(); }
        catch (Exception e) { return Ccw.Fail(what, e); }
    }

    static IntPtr MakeMap()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Composition_ImplicitAnimationCollection), sizeof(IntPtr) * 13);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)&Lookup;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetSize;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, byte*, int>)&HasKey;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetView;
        v[10] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, byte*, int>)&Insert;
        v[11] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&Remove;
        v[12] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Clear;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Lookup(IntPtr b, IntPtr key, IntPtr* value) => Run("Lookup", () =>
    {
        *value = IntPtr.Zero;
        if (!Map(b).TryGetValue(HString.Read(key), out var v)) return unchecked((int)0x8000000B);   /* E_BOUNDS */
        *value = Boxing.BoxAs(v, Iids.UI_Composition_ICompositionAnimationBase);
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetSize(IntPtr b, uint* size) => Run("get_Size", () => { *size = (uint)Map(b).Count; return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int HasKey(IntPtr b, IntPtr key, byte* found) => Run("HasKey", () => { *found = (byte)(Map(b).ContainsKey(HString.Read(key)) ? 1 : 0); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetView(IntPtr b, IntPtr* view) { Ccw.NotImplemented("ImplicitAnimationCollection.GetView"); *view = IntPtr.Zero; return unchecked((int)0x80004001); }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Insert(IntPtr b, IntPtr key, IntPtr value, byte* replaced) => Run("Insert", () =>
    {
        if (Shim.UnoOf(value) is not { } animation) return unchecked((int)0x80070057);
        var name = HString.Read(key);
        *replaced = (byte)(Map(b).ContainsKey(name) ? 1 : 0);
        Map(b)[name] = animation;
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Remove(IntPtr b, IntPtr key) => Run("Remove", () => Map(b).Remove(HString.Read(key)) ? 0 : unchecked((int)0x8000000B));
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Clear(IntPtr b) => Run("Clear", () => { Map(b).Clear(); return 0; });
}

/* what an expression can read of an element of XAML (IAnimationObject): its properties, kept in a property set that follows its layout */
static class ElementInExpressions
{
    static readonly ConditionalWeakTable<Microsoft.UI.Xaml.UIElement, Muc.CompositionPropertySet> sets = new();

    internal static Muc.CompositionPropertySet Of(Microsoft.UI.Xaml.UIElement element) => sets.GetValue(element, static e =>
    {
        var set = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(e).Compositor.CreatePropertySet();
        var known = (Size: new System.Numerics.Vector2(float.NaN), Offset: new System.Numerics.Vector3(float.NaN), Translation: new System.Numerics.Vector3(float.NaN), Opacity: float.NaN);
        void Read()
        {
            if (e.ActualSize != known.Size) set.InsertVector2("ActualSize", known.Size = e.ActualSize);
            if (e.ActualOffset != known.Offset) set.InsertVector3("ActualOffset", known.Offset = e.ActualOffset);
            if (e.Translation != known.Translation) set.InsertVector3("Translation", known.Translation = e.Translation);
            if ((float)e.Opacity != known.Opacity) set.InsertScalar("Opacity", known.Opacity = (float)e.Opacity);
        }
        Read();
        if (e is Microsoft.UI.Xaml.FrameworkElement f) f.LayoutUpdated += (_, _) => Read();
        return set;
    });
}
