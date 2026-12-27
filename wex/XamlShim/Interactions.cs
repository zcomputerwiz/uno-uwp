// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Composition.Interactions: a control of the application's own that is panned by touch or a touchpad makes a VisualInteractionSource for its
// visual and an InteractionTracker for its position, each with the class's static Create. The visual and the compositor they are given are XAML's, so
// Uno's classes serve them; the classes here are the only ones of Windows.UI.Composition that the shim can activate (Activation.cs). A visual or
// compositor of Wine's own is no argument for them.
//
// The values that change where a pan comes to rest (snap points: InteractionTrackerInertiaRestingValue and the like) are kept and not applied: Uno's
// tracker has none, and a pan ends where it runs out.
using System.Runtime.InteropServices;
using Muc = Microsoft.UI.Composition;
using Interactions = Microsoft.UI.Composition.Interactions;

namespace XamlShim.Abi;

static class CompositionStatics
{
    internal const int E_INVALIDARG = unchecked((int)0x80070057);

    /* made by their own statics from an object that XAML handed out */
    internal static bool Activatable(string name) =>
        name == "Windows.UI.Composition.CompositionPath" || name.StartsWith("Windows.UI.Composition.Interactions.", StringComparison.Ordinal) && name["Windows.UI.Composition.Interactions.".Length..] is
            "InteractionTracker" or "VisualInteractionSource" or "InteractionTrackerInertiaRestingValue" or "InteractionTrackerInertiaMotion" or
            "InteractionTrackerInertiaNaturalMotion" or "CompositionConditionalValue";

    internal static unsafe int Make<T>(IntPtr compositor, Func<Muc.Compositor, object> create, Guid iid, IntPtr* result) where T : ShimObject, new()
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(compositor) is not Muc.Compositor uno) return E_INVALIDARG;
        var made = create(uno);
        *result = Ccw.Get(Ccw.Wrap(made, () => new T { UnoObject = made }), iid);
        return 0;
    }
}

public abstract class OwnInertiaValue(Muc.Compositor compositor) : OwnCompositionObject(compositor)
{
    public Muc.ExpressionAnimation? Condition { get; set; }
}
public sealed class OwnRestingValue(Muc.Compositor compositor) : OwnInertiaValue(compositor) { public Muc.ExpressionAnimation? RestingValue { get; set; } }
public sealed class OwnInertiaMotion(Muc.Compositor compositor) : OwnInertiaValue(compositor) { public Muc.ExpressionAnimation? Motion { get; set; } }
public sealed class OwnNaturalMotion(Muc.Compositor compositor) : OwnInertiaValue(compositor) { public object? NaturalMotion { get; set; } }
public sealed class OwnConditionalValue(Muc.Compositor compositor) : OwnInertiaValue(compositor) { public Muc.ExpressionAnimation? Value { get; set; } }

public unsafe partial class UI_Composition_Interactions_InteractionTrackerInertiaRestingValue_Factory
{
    int IUI_Composition_Interactions_IInteractionTrackerInertiaRestingValueStatics_Abi.Create(IntPtr compositor, IntPtr* result) =>
        CompositionStatics.Make<UI_Composition_Interactions_InteractionTrackerInertiaRestingValue>(compositor, c => new OwnRestingValue(c),
            Iids.UI_Composition_Interactions_IInteractionTrackerInertiaRestingValue, result);
}

public unsafe partial class UI_Composition_Interactions_InteractionTrackerInertiaMotion_Factory
{
    int IUI_Composition_Interactions_IInteractionTrackerInertiaMotionStatics_Abi.Create(IntPtr compositor, IntPtr* result) =>
        CompositionStatics.Make<UI_Composition_Interactions_InteractionTrackerInertiaMotion>(compositor, c => new OwnInertiaMotion(c),
            Iids.UI_Composition_Interactions_IInteractionTrackerInertiaMotion, result);
}

public unsafe partial class UI_Composition_Interactions_InteractionTrackerInertiaNaturalMotion_Factory
{
    int IUI_Composition_Interactions_IInteractionTrackerInertiaNaturalMotionStatics_Abi.Create(IntPtr compositor, IntPtr* result) =>
        CompositionStatics.Make<UI_Composition_Interactions_InteractionTrackerInertiaNaturalMotion>(compositor, c => new OwnNaturalMotion(c),
            Iids.UI_Composition_Interactions_IInteractionTrackerInertiaNaturalMotion, result);
}

public unsafe partial class UI_Composition_Interactions_CompositionConditionalValue_Factory
{
    int IUI_Composition_Interactions_ICompositionConditionalValueStatics_Abi.Create(IntPtr compositor, IntPtr* result) =>
        CompositionStatics.Make<UI_Composition_Interactions_CompositionConditionalValue>(compositor, c => new OwnConditionalValue(c),
            Iids.UI_Composition_Interactions_ICompositionConditionalValue, result);
}

public unsafe partial class UI_Composition_Interactions_VisualInteractionSource_Factory
{
    int IUI_Composition_Interactions_IVisualInteractionSourceStatics_Abi.Create(IntPtr source, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(source) is not Muc.Visual visual) return CompositionStatics.E_INVALIDARG;
        *result = Boxing.BoxAs(Interactions.VisualInteractionSource.Create(visual), Iids.UI_Composition_Interactions_IVisualInteractionSource);
        return 0;
    }

    /* a XAML element, by the visual ElementCompositionPreview gives for it */
    int IUI_Composition_Interactions_IVisualInteractionSourceStatics2_Abi.CreateFromIVisualElement(IntPtr source, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(source) is not Microsoft.UI.Xaml.UIElement element) return CompositionStatics.E_INVALIDARG;
        *result = Boxing.BoxAs(Interactions.VisualInteractionSource.Create(Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element)),
                               Iids.UI_Composition_Interactions_IVisualInteractionSource);
        return 0;
    }
}

public unsafe partial class UI_Composition_Interactions_InteractionTracker_Factory
{
    int IUI_Composition_Interactions_IInteractionTrackerStatics_Abi.Create(IntPtr compositor, IntPtr* result) => Make(compositor, new NativeTrackerOwner(IntPtr.Zero), result);

    int IUI_Composition_Interactions_IInteractionTrackerStatics_Abi.CreateWithOwner(IntPtr compositor, IntPtr owner, IntPtr* result) =>
        Make(compositor, new NativeTrackerOwner(owner), result);

    static int Make(IntPtr compositor, NativeTrackerOwner owner, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(compositor) is not Muc.Compositor uno) return CompositionStatics.E_INVALIDARG;
        var tracker = Interactions.InteractionTracker.CreateWithOwner(uno, owner);
        NativeTrackerOwner.Rests(tracker, tracker.Position, tracker.Scale);
        *result = Boxing.BoxAs(tracker, Iids.UI_Composition_Interactions_IInteractionTracker);
        return 0;
    }
}

/* which axes the mouse wheel moves: kept; Uno's source takes the wheel, or does not, by its ManipulationRedirectionMode alone */
public sealed class OwnWheelAxes(Muc.Compositor compositor) : OwnCompositionObject(compositor)
{
    /* InteractionSourceRedirectionMode: Enabled */
    public int PositionXSourceMode { get; set; } = 1;
    public int PositionYSourceMode { get; set; } = 1;
    public int ScaleSourceMode { get; set; } = 1;
}

public unsafe partial class UI_Composition_Interactions_VisualInteractionSource
{
    OwnWheelAxes? wheel;

    int IUI_Composition_Interactions_IVisualInteractionSource3_Abi.get_PointerWheelConfig(IntPtr* result)
    {
        wheel ??= new OwnWheelAxes(((Interactions.VisualInteractionSource)UnoObject!).Compositor);
        *result = Ccw.Get(Ccw.Wrap(wheel, () => new UI_Composition_Interactions_InteractionSourceConfiguration { UnoObject = wheel }),
                          Iids.UI_Composition_Interactions_IInteractionSourceConfiguration);
        return 0;
    }

    /* what a source changes of a pan while it goes on (a list that is pulled to refresh) */
    static int NotApplied(string which) { Ccw.Log($"VisualInteractionSource.{which}: kept, not applied"); return 0; }
    int IUI_Composition_Interactions_IVisualInteractionSource2_Abi.ConfigureCenterPointXModifiers(IntPtr values) => NotApplied("ConfigureCenterPointXModifiers");
    int IUI_Composition_Interactions_IVisualInteractionSource2_Abi.ConfigureCenterPointYModifiers(IntPtr values) => NotApplied("ConfigureCenterPointYModifiers");
    int IUI_Composition_Interactions_IVisualInteractionSource2_Abi.ConfigureDeltaPositionXModifiers(IntPtr values) => NotApplied("ConfigureDeltaPositionXModifiers");
    int IUI_Composition_Interactions_IVisualInteractionSource2_Abi.ConfigureDeltaPositionYModifiers(IntPtr values) => NotApplied("ConfigureDeltaPositionYModifiers");
    int IUI_Composition_Interactions_IVisualInteractionSource2_Abi.ConfigureDeltaScaleModifiers(IntPtr values) => NotApplied("ConfigureDeltaScaleModifiers");
}

public unsafe partial class UI_Composition_Interactions_InteractionTracker
{
    /* the option of the last one (a scale animation may go on) is about animations of the scale, which Uno's tracker does not have */
    int IUI_Composition_Interactions_IInteractionTracker5_Abi.TryUpdatePositionWithOption(System.Numerics.Vector3 value, int option, int updateOption, int* result) =>
        ((IUI_Composition_Interactions_IInteractionTracker4_Abi)this).TryUpdatePositionWithOption(value, option, result);

    int IUI_Composition_Interactions_IInteractionTracker_Abi.get_NaturalRestingPosition(System.Numerics.Vector3* result)
    {
        ((Interactions.InteractionTracker)UnoObject!).Properties.TryGetVector3("NaturalRestingPosition", out *result);
        return 0;
    }

    int IUI_Composition_Interactions_IInteractionTracker_Abi.get_NaturalRestingScale(float* result)
    {
        ((Interactions.InteractionTracker)UnoObject!).Properties.TryGetScalar("NaturalRestingScale", out *result);
        return 0;
    }

    static int NotApplied(string which) { Ccw.Log($"InteractionTracker.{which}: kept, not applied"); return 0; }
    int IUI_Composition_Interactions_IInteractionTracker_Abi.ConfigurePositionXInertiaModifiers(IntPtr modifiers) => NotApplied("ConfigurePositionXInertiaModifiers");
    int IUI_Composition_Interactions_IInteractionTracker_Abi.ConfigurePositionYInertiaModifiers(IntPtr modifiers) => NotApplied("ConfigurePositionYInertiaModifiers");
    int IUI_Composition_Interactions_IInteractionTracker_Abi.ConfigureScaleInertiaModifiers(IntPtr modifiers) => NotApplied("ConfigureScaleInertiaModifiers");
    int IUI_Composition_Interactions_IInteractionTracker2_Abi.ConfigureCenterPointXInertiaModifiers(IntPtr values) => NotApplied("ConfigureCenterPointXInertiaModifiers");
    int IUI_Composition_Interactions_IInteractionTracker2_Abi.ConfigureCenterPointYInertiaModifiers(IntPtr values) => NotApplied("ConfigureCenterPointYInertiaModifiers");
    int IUI_Composition_Interactions_IInteractionTracker3_Abi.ConfigureVector2PositionInertiaModifiers(IntPtr modifiers) => NotApplied("ConfigureVector2PositionInertiaModifiers");

    int IUI_Composition_Interactions_IInteractionTracker_Abi.get_Owner(IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (((Interactions.InteractionTracker)UnoObject!).Owner is NativeTrackerOwner { Pointer: var owner } && owner != IntPtr.Zero)
        {
            Ccw.ComAddRef(owner);
            *result = owner;
        }
        return 0;
    }
}

/* the application's IInteractionTrackerOwner, if it gave one, which hears of the tracker's states and values. It also keeps where the pan will come to rest
 * as properties of the tracker, for expressions: the place itself, but while it runs out. */
sealed unsafe class NativeTrackerOwner : Interactions.IInteractionTrackerOwner
{
    static readonly Guid iid = new("db2e8af3-4deb-4e53-b29c-b06c9f96d651");
    internal readonly IntPtr Pointer;

    internal NativeTrackerOwner(IntPtr owner)
    {
        if (owner != IntPtr.Zero) Marshal.ThrowExceptionForHR(Ccw.QueryInterface(owner, iid, out Pointer));
    }

    ~NativeTrackerOwner() { if (Pointer != IntPtr.Zero) Ccw.ComRelease(Pointer); }

    bool running;

    internal static void Rests(Interactions.InteractionTracker tracker, System.Numerics.Vector3 position, float scale)
    {
        tracker.Properties.InsertVector3("NaturalRestingPosition", position);
        tracker.Properties.InsertScalar("NaturalRestingScale", scale);
    }

    /* the interface's methods, each (tracker, arguments), after IInspectable's six */
    void Tell(int slot, Interactions.InteractionTracker tracker, object args, Guid argsIid)
    {
        if (args is Interactions.InteractionTrackerInertiaStateEnteredArgs inertia) Rests(tracker, inertia.NaturalRestingPosition, inertia.NaturalRestingScale);
        else if (args is not Interactions.InteractionTrackerValuesChangedArgs || !running) Rests(tracker, tracker.Position, tracker.Scale);
        if (args is not Interactions.InteractionTrackerValuesChangedArgs) running = args is Interactions.InteractionTrackerInertiaStateEnteredArgs;
        if (Ccw.Calls) Ccw.Log($"tracker {args.GetType().Name}: position {tracker.Position}, up to {tracker.MaxPosition}");
        if (Pointer == IntPtr.Zero) return;
        IntPtr sender = Boxing.BoxAs(tracker, Iids.UI_Composition_Interactions_IInteractionTracker), given = Boxing.BoxAs(args, argsIid);
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)(*(IntPtr**)Pointer)[6 + slot])(Pointer, sender, given);
            if (hr < 0) Ccw.Log($"the tracker's owner, {args.GetType().Name}: {hr:x8}");
        }
        finally
        {
            if (sender != IntPtr.Zero) Ccw.ComRelease(sender);
            if (given != IntPtr.Zero) Ccw.ComRelease(given);
        }
    }

    public void CustomAnimationStateEntered(Interactions.InteractionTracker sender, Interactions.InteractionTrackerCustomAnimationStateEnteredArgs args) =>
        Tell(0, sender, args, Iids.UI_Composition_Interactions_IInteractionTrackerCustomAnimationStateEnteredArgs);
    public void IdleStateEntered(Interactions.InteractionTracker sender, Interactions.InteractionTrackerIdleStateEnteredArgs args) =>
        Tell(1, sender, args, Iids.UI_Composition_Interactions_IInteractionTrackerIdleStateEnteredArgs);
    public void InertiaStateEntered(Interactions.InteractionTracker sender, Interactions.InteractionTrackerInertiaStateEnteredArgs args) =>
        Tell(2, sender, args, Iids.UI_Composition_Interactions_IInteractionTrackerInertiaStateEnteredArgs);
    public void InteractingStateEntered(Interactions.InteractionTracker sender, Interactions.InteractionTrackerInteractingStateEnteredArgs args) =>
        Tell(3, sender, args, Iids.UI_Composition_Interactions_IInteractionTrackerInteractingStateEnteredArgs);
    public void RequestIgnored(Interactions.InteractionTracker sender, Interactions.InteractionTrackerRequestIgnoredArgs args) =>
        Tell(4, sender, args, Iids.UI_Composition_Interactions_IInteractionTrackerRequestIgnoredArgs);
    public void ValuesChanged(Interactions.InteractionTracker sender, Interactions.InteractionTrackerValuesChangedArgs args) =>
        Tell(5, sender, args, Iids.UI_Composition_Interactions_IInteractionTrackerValuesChangedArgs);
}
