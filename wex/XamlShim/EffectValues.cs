// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The values of a drawn effect that an application changes afterwards: brush.Properties.InsertScalar("Blur.BlurAmount", 8), or an animation of
// "Fade.Opacity" on the brush. Uno draws an effect with the values it was described with. Each brush has a description of its own here (NativeEffect),
// whose values can be changed; the brush then draws its graph anew. And the frames of an animation on something that is not a visual.
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

/* what Uno.UI.Composition keeps to itself */
static class Internals
{
    const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly Func<Muc.CompositionAnimation, int> started = typeof(Muc.CompositionAnimation).GetProperty("StartedObjectCount", inside)!.GetGetMethod(true)!.CreateDelegate<Func<Muc.CompositionAnimation, int>>();
    static readonly Action<Muc.CompositionAnimation> raise = typeof(Muc.CompositionAnimation).GetMethod("RaiseAnimationFrame", inside)!.CreateDelegate<Action<Muc.CompositionAnimation>>();
    static readonly Func<Muc.CompositionPropertySet, Muc.CompositionObject?> owner =
        typeof(Muc.CompositionPropertySet).GetProperty("Owner", inside)!.GetGetMethod(true)!.CreateDelegate<Func<Muc.CompositionPropertySet, Muc.CompositionObject?>>();
    static readonly EventInfo stopped = typeof(Muc.KeyFrameAnimation).GetEvent("Stopped", inside)!;

    /* on how many objects it runs */
    internal static int Started(this Muc.CompositionAnimation animation) => started(animation);
    internal static void Frame(this Muc.CompositionAnimation animation) => raise(animation);
    /* the object whose Properties the set is */
    internal static Muc.CompositionObject? OwnerOf(Muc.CompositionPropertySet set) => owner(set);
    internal static void AddStopped(Muc.KeyFrameAnimation animation, EventHandler handler) => stopped.GetAddMethod(true)!.Invoke(animation, [handler]);
    internal static void RemoveStopped(Muc.KeyFrameAnimation animation, EventHandler handler) => stopped.GetRemoveMethod(true)!.Invoke(animation, [handler]);
}

static class EffectValues
{
    const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly FieldInfo description = typeof(Muc.CompositionEffectBrush).GetField("_effect", inside)!;
    static readonly FieldInfo scale = typeof(Muc.CompositionEffectBrush).GetField("_currentScale", inside)!;
    static readonly MethodInfo changed = typeof(Muc.CompositionObject).GetMethod("OnPropertyChanged", inside, [typeof(string), typeof(bool)])!;
    static readonly ConditionalWeakTable<Muc.CompositionEffectBrush, Muc.CompositionPropertySet> animated = new();

    /* right after a factory made the brush: the factory's description serves all its brushes */
    internal static void Own(Muc.CompositionEffectBrush brush)
    {
        if (description.GetValue(brush) is NativeEffect shared) description.SetValue(brush, shared.Copy());
    }

    /* "Fade.Opacity": the effect of that name in the graph, and its property */
    static (NativeEffect Effect, uint Index)? Find(Muc.CompositionEffectBrush brush, string name)
    {
        var dot = name.IndexOf('.');
        return dot > 0 && (description.GetValue(brush) as NativeEffect)?.Named(name[..dot]) is { } effect && effect.IndexOf(name[(dot + 1)..]) is { } index ? (effect, index) : null;
    }

    /* false: no such value */
    internal static bool Write(Muc.CompositionEffectBrush brush, string name, object value)
    {
        if (Find(brush, name) is not { } place) return false;
        if (!place.Effect.Set(place.Index, value)) return true;
        /* its graph is of another scale than any that is asked for, and is made again when the brush is drawn next */
        scale.SetValue(brush, new Vector2(float.NaN));
        changed.Invoke(brush, [name, false]);
        return true;
    }

    internal static object? Read(Muc.CompositionEffectBrush brush, string name) => Find(brush, name) is { } place ? place.Effect.GetProperty(place.Index) : null;

    /* the animation runs on a property set of its own, under the name without its dot, and each value goes to the effect */
    internal static bool Start(Muc.CompositionEffectBrush brush, string name, Muc.CompositionAnimation animation)
    {
        if (Read(brush, name) is not { } now) return false;
        var set = animated.GetValue(brush, static b => b.Compositor.CreatePropertySet());
        var key = Key(name);
        set.StopAnimation(key);
        AnimatedProperties.Put(set, key, now);
        if (AnimatedProperties.Get(set, key, now.GetType()) == null) return false;     /* a type that is not animated */
        AnimatedProperties.Run(set, key, animation, () =>
        {
            if (AnimatedProperties.Get(set, key, now.GetType()) is { } value) Write(brush, name, value);
        });
        return true;
    }

    internal static void Stop(Muc.CompositionEffectBrush brush, string name)
    {
        if (animated.TryGetValue(brush, out var set)) set.StopAnimation(Key(name));
    }

    static string Key(string name) => name.Replace('.', '_');
}

/* Uno runs a key frame animation on the frames of the window that its visual is in. One on a brush, a colour, a shape or a set of values belongs to no
 * visual, and never ran: it had no value but its first, and no end. Such an animation is evaluated here, on a timer of its thread. */
static class AnimationFrames
{
    sealed class OfThread
    {
        public readonly List<(WeakReference<Muc.CompositionAnimation> Animation, WeakReference<Muc.CompositionObject> Host)> Running = new();
        public DispatcherQueueTimer? Timer;
    }

    [ThreadStatic] static OfThread? here;

    internal static int Running => here?.Running.Count ?? 0;

    /* right after host.StartAnimation(..., animation); what runs it is kept by the host alone, so that an endless one goes with its host */
    internal static void Drive(Muc.CompositionAnimation animation, Muc.CompositionObject host)
    {
        if (animation is not Muc.KeyFrameAnimation || animation.Started() == 0 || host is Muc.Visual || host is Muc.CompositionPropertySet set && Internals.OwnerOf(set) is Muc.Visual) return;
        var mine = here ??= new();
        if (mine.Running.Any(r => r.Animation.TryGetTarget(out var a) && a == animation)) return;
        if (mine.Timer == null)
        {
            if (DispatcherQueue.GetForCurrentThread() is not { } queue) return;
            mine.Timer = queue.CreateTimer();
            mine.Timer.Interval = TimeSpan.FromMilliseconds(16);
            mine.Timer.Tick += (_, _) => Frame(mine);
        }
        mine.Running.Add((new(animation), new(host)));
        if (mine.Running.Count == 1) mine.Timer.Start();
    }

    static void Frame(OfThread mine)
    {
        foreach (var entry in mine.Running.ToArray())
        {
            if (entry.Animation.TryGetTarget(out var animation) && entry.Host.TryGetTarget(out _) && animation.Started() > 0)
            {
                try { animation.Frame(); }
                catch (Exception e)
                {
                    Ccw.Log($"animation: {(e is TargetInvocationException { InnerException: { } inner } ? inner : e).Message.Split('\n')[0]}: ended");
                    mine.Running.Remove(entry);
                    continue;
                }
                if (animation.Started() > 0) continue;
            }
            mine.Running.Remove(entry);
        }
        if (mine.Running.Count == 0) mine.Timer!.Stop();
    }
}

/* CompositionPropertySet.Insert...: the generated body, and an effect brush whose set this is takes the value */
public unsafe partial class UI_Composition_CompositionPropertySet
{
    void Inserted(string name, object value)
    {
        if (Internals.OwnerOf(Set) is Muc.CompositionEffectBrush brush) EffectValues.Write(brush, name, value);
    }

    int IUI_Composition_ICompositionPropertySet_Abi.InsertScalar(IntPtr propertyName, float value)
    {
        var name = HString.Read(propertyName);
        Told(Set, () => Set.InsertScalar(name, value));
        Inserted(name, value);
        return 0;
    }

    int IUI_Composition_ICompositionPropertySet_Abi.InsertColor(IntPtr propertyName, UI_Color value)
    {
        var name = HString.Read(propertyName);
        var color = Windows.UI.Color.FromArgb(value.A, value.R, value.G, value.B);
        Told(Set, () => Set.InsertColor(name, color));
        Inserted(name, color);
        return 0;
    }

    int IUI_Composition_ICompositionPropertySet_Abi.InsertVector2(IntPtr propertyName, Vector2 value)
    {
        var name = HString.Read(propertyName);
        Told(Set, () => Set.InsertVector2(name, value));
        Inserted(name, value);
        return 0;
    }

    int IUI_Composition_ICompositionPropertySet_Abi.InsertVector3(IntPtr propertyName, Vector3 value)
    {
        var name = HString.Read(propertyName);
        Told(Set, () => Set.InsertVector3(name, value));
        Inserted(name, value);
        return 0;
    }
}
