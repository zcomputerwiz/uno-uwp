// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Media.Animation.ConnectedAnimationService: an element that seems to move from one page to the next. Uno has
// the classes without a body. An application prepares an animation under a key on the page it leaves and starts it on the
// next one; here it can prepare and find it, and TryStart answers false, "the animation was not started": the element is
// simply at its new place.
using System.Reflection;
using Animations = Microsoft.UI.Xaml.Media.Animation;

namespace XamlShim.Abi;

static class ConnectedAnimations
{
    /* a prepared animation that nobody starts is gone after 3 seconds (its documentation) */
    static readonly TimeSpan lifetime = TimeSpan.FromSeconds(3);

    static readonly Dictionary<string, (Animations.ConnectedAnimation Animation, long Prepared)> prepared = new(StringComparer.Ordinal);

    /* one for the view, as the framework's other objects of a view */
    internal static readonly Animations.ConnectedAnimationService Service = Make<Animations.ConnectedAnimationService>();

    internal static long DefaultDuration = TimeSpan.FromMilliseconds(300).Ticks;
    internal static object? DefaultEasing;

    static T Make<T>() => (T)Activator.CreateInstance(typeof(T), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, null, null)!;

    internal static Animations.ConnectedAnimation Prepare(string key)
    {
        var animation = Make<Animations.ConnectedAnimation>();
        lock (prepared) prepared[key] = (animation, Environment.TickCount64);
        return animation;
    }

    internal static Animations.ConnectedAnimation? Find(string key)
    {
        lock (prepared)
        {
            if (!prepared.TryGetValue(key, out var found)) return null;
            if (Environment.TickCount64 - found.Prepared <= lifetime.TotalMilliseconds) return found.Animation;
            prepared.Remove(key);
            return null;
        }
    }

    /* started or cancelled: no longer found under its key */
    internal static void Forget(object? animation)
    {
        lock (prepared)
            foreach (var key in prepared.Where(p => ReferenceEquals(p.Value.Animation, animation)).Select(p => p.Key).ToList()) prepared.Remove(key);
    }
}

public unsafe partial class UI_Xaml_Media_Animation_ConnectedAnimationService_Factory
{
    int IUI_Xaml_Media_Animation_IConnectedAnimationServiceStatics_Abi.GetForCurrentView(IntPtr* result)
    {
        *result = Boxing.BoxAs(ConnectedAnimations.Service, Iids.UI_Xaml_Media_Animation_IConnectedAnimationService);
        return 0;
    }
}

public unsafe partial class UI_Xaml_Media_Animation_ConnectedAnimationService
{
    int IUI_Xaml_Media_Animation_IConnectedAnimationService_Abi.get_DefaultDuration(long* result) { *result = ConnectedAnimations.DefaultDuration; return 0; }
    int IUI_Xaml_Media_Animation_IConnectedAnimationService_Abi.put_DefaultDuration(long value) { ConnectedAnimations.DefaultDuration = value; return 0; }

    int IUI_Xaml_Media_Animation_IConnectedAnimationService_Abi.get_DefaultEasingFunction(IntPtr* result)
    {
        *result = ConnectedAnimations.DefaultEasing == null ? IntPtr.Zero : Boxing.BoxAs(ConnectedAnimations.DefaultEasing, Iids.UI_Composition_ICompositionEasingFunction);
        return 0;
    }

    int IUI_Xaml_Media_Animation_IConnectedAnimationService_Abi.put_DefaultEasingFunction(IntPtr value)
    {
        ConnectedAnimations.DefaultEasing = value == IntPtr.Zero ? null : Boxing.Unbox(value);
        return 0;
    }

    int IUI_Xaml_Media_Animation_IConnectedAnimationService_Abi.PrepareToAnimate(IntPtr key, IntPtr source, IntPtr* result)
    {
        *result = Boxing.BoxAs(ConnectedAnimations.Prepare(HString.Read(key)), Iids.UI_Xaml_Media_Animation_IConnectedAnimation);
        return 0;
    }

    int IUI_Xaml_Media_Animation_IConnectedAnimationService_Abi.GetAnimation(IntPtr key, IntPtr* result)
    {
        *result = ConnectedAnimations.Find(HString.Read(key)) is { } animation ? Boxing.BoxAs(animation, Iids.UI_Xaml_Media_Animation_IConnectedAnimation) : IntPtr.Zero;
        return 0;
    }
}

public unsafe partial class UI_Xaml_Media_Animation_ConnectedAnimation
{
    int IUI_Xaml_Media_Animation_IConnectedAnimation_Abi.TryStart(IntPtr destination, byte* result)
    {
        ConnectedAnimations.Forget(UnoObject);
        *result = 0;
        return 0;
    }

    int IUI_Xaml_Media_Animation_IConnectedAnimation_Abi.Cancel() { ConnectedAnimations.Forget(UnoObject); return 0; }

    int IUI_Xaml_Media_Animation_IConnectedAnimation2_Abi.TryStartWithCoordinatedElements(IntPtr destination, IntPtr coordinatedElements, byte* result)
    {
        ConnectedAnimations.Forget(UnoObject);
        *result = 0;
        return 0;
    }

    /* how the element would move: kept for the application, nothing moves */
    object? configuration;
    int IUI_Xaml_Media_Animation_IConnectedAnimation3_Abi.get_Configuration(IntPtr* result)
    {
        *result = configuration == null ? IntPtr.Zero : Boxing.BoxAs(configuration, Iids.UI_Xaml_Media_Animation_IConnectedAnimationConfiguration);
        return 0;
    }
    int IUI_Xaml_Media_Animation_IConnectedAnimation3_Abi.put_Configuration(IntPtr value)
    {
        configuration = value == IntPtr.Zero ? null : Boxing.Unbox(value);
        return 0;
    }

    byte scales = 1;
    int IUI_Xaml_Media_Animation_IConnectedAnimation2_Abi.get_IsScaleAnimationEnabled(byte* result) { *result = scales; return 0; }
    int IUI_Xaml_Media_Animation_IConnectedAnimation2_Abi.put_IsScaleAnimationEnabled(byte value) { scales = value; return 0; }
    int IUI_Xaml_Media_Animation_IConnectedAnimation2_Abi.SetAnimationComponent(int component, IntPtr animation) => 0;
}

public unsafe partial class UI_Xaml_Media_Animation_GravityConnectedAnimationConfiguration
{
    byte shadow = 1;
    int IUI_Xaml_Media_Animation_IGravityConnectedAnimationConfiguration2_Abi.get_IsShadowEnabled(byte* result) { *result = shadow; return 0; }
    int IUI_Xaml_Media_Animation_IGravityConnectedAnimationConfiguration2_Abi.put_IsShadowEnabled(byte value) { shadow = value; return 0; }
}
