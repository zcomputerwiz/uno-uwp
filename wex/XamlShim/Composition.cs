// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Composition members over Uno's compositor that the generator does not map: Windows.Foundation.TimeSpan
// values (100-nanosecond ticks).

using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

public unsafe partial class UI_Composition_KeyFrameAnimation
{
    Muc.KeyFrameAnimation Animation => (Muc.KeyFrameAnimation)UnoObject!;

    public int get_Duration(long* result) { *result = Animation.Duration.Ticks; return 0; }
    public int put_Duration(long value) { Animation.Duration = TimeSpan.FromTicks(value); return 0; }
    public int get_DelayTime(long* result) { *result = Animation.DelayTime.Ticks; return 0; }
    public int put_DelayTime(long value) { Animation.DelayTime = TimeSpan.FromTicks(value); return 0; }
}

/* A key frame whose value is an expression Uno's parser does not take (what Expressions.cs cannot write differently): it is left out,
 * and the application, which may make it in a control's constructor, goes on. */
public unsafe partial class UI_Composition_KeyFrameAnimation
{
    int IUI_Composition_IKeyFrameAnimation_Abi.InsertExpressionKeyFrame(float normalizedProgressKey, IntPtr value) =>
        InsertExpression(normalizedProgressKey, value, null);

    int IUI_Composition_IKeyFrameAnimation_Abi.InsertExpressionKeyFrameWithEasingFunction(float normalizedProgressKey, IntPtr value, IntPtr easingFunction) =>
        InsertExpression(normalizedProgressKey, value, Shim.UnoOf(easingFunction) as Muc.CompositionEasingFunction);

    int InsertExpression(float key, IntPtr value, Muc.CompositionEasingFunction? easing)
    {
        var text = HString.Read(value);
        try
        {
            var known = Expressions.ForUno(text);
            if (easing == null) Animation.InsertExpressionKeyFrame(key, known);
            else Animation.InsertExpressionKeyFrame(key, known, easing);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or NotImplementedException)
        {
            Ccw.Log($"InsertExpressionKeyFrame {key} \"{text}\": left out, {e.Message.Split('\n')[0]}");
        }
        return 0;
    }
}

/* Window.Compositor: Uno's compositor, the one of every element's visual (ElementCompositionPreview), so that what an application
 * makes with it fits together. The window's own object is not Uno's, so the generated body found nothing and gave a null. */
public unsafe partial class UI_Xaml_Window
{
    static Muc.Compositor? compositor;

    int IUI_Xaml_IWindow3_Abi.get_Compositor(IntPtr* result)
    {
        compositor ??= Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(new Microsoft.UI.Xaml.Controls.Grid()).Compositor;
        *result = Boxing.BoxAs(compositor, Iids.UI_Composition_ICompositor);
        return 0;
    }
}

/* What a new brush starts with, as Windows 11 says (a new Compositor's brushes read back): the points of a gradient are parts of the painted area, and a surface
 * is fitted into it, in the middle. Uno starts with pixels, and with a surface as large as it is at the top left. */
static class NewBrushes
{
    internal static T Gradient<T>(T brush) where T : Muc.CompositionGradientBrush { brush.MappingMode = Muc.CompositionMappingMode.Relative; return brush; }

    internal static Muc.CompositionSurfaceBrush Surface(Muc.CompositionSurfaceBrush brush)
    {
        brush.Stretch = Muc.CompositionStretch.Uniform;
        brush.HorizontalAlignmentRatio = brush.VerticalAlignmentRatio = 0.5f;
        return brush;
    }
}

public unsafe partial class UI_Composition_Compositor
{
    int IUI_Composition_ICompositor_Abi.CreateSurfaceBrush(IntPtr* result)
    {
        *result = Boxing.BoxAs(NewBrushes.Surface(((Muc.Compositor)UnoObject!).CreateSurfaceBrush()), Iids.UI_Composition_ICompositionSurfaceBrush);
        return 0;
    }

    int IUI_Composition_ICompositor4_Abi.CreateLinearGradientBrush(IntPtr* result)
    {
        *result = Boxing.BoxAs(NewBrushes.Gradient(((Muc.Compositor)UnoObject!).CreateLinearGradientBrush()), Iids.UI_Composition_ICompositionLinearGradientBrush);
        return 0;
    }

    int IUI_Composition_ICompositorWithRadialGradient_Abi.CreateRadialGradientBrush(IntPtr* result)
    {
        *result = Boxing.BoxAs(NewBrushes.Gradient(((Muc.Compositor)UnoObject!).CreateRadialGradientBrush()), Iids.UI_Composition_ICompositionRadialGradientBrush);
        return 0;
    }
}

/* Uno has the easing function and no public way to make one with an application's control points */
public unsafe partial class UI_Composition_Compositor
{
    int IUI_Composition_ICompositor_Abi.CreateCubicBezierEasingFunction(System.Numerics.Vector2 controlPoint1, System.Numerics.Vector2 controlPoint2, IntPtr* result)
    {
        var easing = Activator.CreateInstance(typeof(Muc.CubicBezierEasingFunction),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null,
            [(Muc.Compositor)UnoObject!, controlPoint1, controlPoint2], null);
        *result = Boxing.BoxAs(easing, Iids.UI_Composition_ICubicBezierEasingFunction);
        return 0;
    }
}

/* CompositionPropertySet.TryGet...: the generator leaves out a method that gives a structure and a state */
public unsafe partial class UI_Composition_CompositionPropertySet
{
    Muc.CompositionPropertySet Set => (Muc.CompositionPropertySet)UnoObject!;

    /* Uno tells everything that uses the set of a new value by going through a list from its end. A formula that changes the same object again on the way goes
     * through it once more and takes out those that are gone, and the outer one then asks for a place behind the end. The value is in the set by then: those that
     * were left out are told again, instead of an error for the application. */
    internal static void Told(Muc.CompositionObject changed, Action change)
    {
        try { change(); return; }
        catch (ArgumentOutOfRangeException e) when (e.StackTrace?.Contains("PropagateChanged") == true) { Ccw.Log("a change in a composition object is told again"); }
        for (int again = 0; ; again++)
            try { changed.PropagateChanged(); return; }
            catch (ArgumentOutOfRangeException) when (again < 3) { }
    }

    int IUI_Composition_ICompositionPropertySet_Abi.TryGetScalar(IntPtr propertyName, float* value, int* result)
    {
        *result = (int)Set.TryGetScalar(HString.Read(propertyName), out var found);
        *value = found;
        return 0;
    }
    int IUI_Composition_ICompositionPropertySet2_Abi.TryGetBoolean(IntPtr propertyName, byte* value, int* result)
    {
        *result = (int)Set.TryGetBoolean(HString.Read(propertyName), out var found);
        *value = found ? (byte)1 : (byte)0;
        return 0;
    }
    int IUI_Composition_ICompositionPropertySet_Abi.TryGetMatrix3x2(IntPtr propertyName, System.Numerics.Matrix3x2* value, int* result)
    {
        *result = (int)Set.TryGetMatrix3x2(HString.Read(propertyName), out var found);
        *value = found;
        return 0;
    }
    int IUI_Composition_ICompositionPropertySet_Abi.TryGetMatrix4x4(IntPtr propertyName, System.Numerics.Matrix4x4* value, int* result)
    {
        *result = (int)Set.TryGetMatrix4x4(HString.Read(propertyName), out var found);
        *value = found;
        return 0;
    }
    int IUI_Composition_ICompositionPropertySet_Abi.TryGetQuaternion(IntPtr propertyName, System.Numerics.Quaternion* value, int* result)
    {
        *result = (int)Set.TryGetQuaternion(HString.Read(propertyName), out var found);
        *value = found;
        return 0;
    }
    int IUI_Composition_ICompositionPropertySet_Abi.TryGetVector2(IntPtr propertyName, System.Numerics.Vector2* value, int* result)
    {
        *result = (int)Set.TryGetVector2(HString.Read(propertyName), out var found);
        *value = found;
        return 0;
    }
    int IUI_Composition_ICompositionPropertySet_Abi.TryGetVector3(IntPtr propertyName, System.Numerics.Vector3* value, int* result)
    {
        *result = (int)Set.TryGetVector3(HString.Read(propertyName), out var found);
        *value = found;
        return 0;
    }
    int IUI_Composition_ICompositionPropertySet_Abi.TryGetVector4(IntPtr propertyName, System.Numerics.Vector4* value, int* result)
    {
        *result = (int)Set.TryGetVector4(HString.Read(propertyName), out var found);
        *value = found;
        return 0;
    }
    int IUI_Composition_ICompositionPropertySet_Abi.TryGetColor(IntPtr propertyName, UI_Color* value, int* result)
    {
        *result = (int)Set.TryGetColor(HString.Read(propertyName), out var found);
        *value = (UI_Color)StructConvert.ToAbi(found, typeof(UI_Color));
        return 0;
    }
}

/* the end of the frame that shows what was changed until now */
public unsafe partial class UI_Composition_Compositor
{
    int IUI_Composition_ICompositor5_Abi.RequestCommitAsync(IntPtr* result)
    {
        *result = Ccw.Get(new CompletedAction(((Muc.Compositor)UnoObject!).RequestCommitAsync().AsTask()), CompletedAction.IID_IAsyncAction);
        return 0;
    }
}

/* AnimatedVisualPlayer.PlayAsync ends when the animation has been played, or stopped */
public unsafe partial class Microsoft_UI_Xaml_Controls_AnimatedVisualPlayer
{
    int IMicrosoft_UI_Xaml_Controls_IAnimatedVisualPlayer_Abi.PlayAsync(double fromProgress, double toProgress, byte looped, IntPtr* result)
    {
        var player = (Microsoft.UI.Xaml.Controls.AnimatedVisualPlayer)UnoObject!;
        *result = Ccw.Get(new CompletedAction(player.PlayAsync(fromProgress, toProgress, looped != 0).AsTask(), player.Stop), CompletedAction.IID_IAsyncAction);
        return 0;
    }
}

/* XamlCompositionBrushBase.CompositionBrush: a protected property of Uno's, which the generated body does not find */
public unsafe partial class UI_Xaml_Media_XamlCompositionBrushBase
{
    Microsoft.UI.Xaml.Media.XamlCompositionBrushBase Base => (Microsoft.UI.Xaml.Media.XamlCompositionBrushBase)UnoObject!;

    int IUI_Xaml_Media_IXamlCompositionBrushBaseProtected_Abi.get_CompositionBrush(IntPtr* result)
    {
        *result = Boxing.BoxAs(Base.GetValue(Microsoft.UI.Xaml.Media.XamlCompositionBrushBase.CompositionBrushProperty), Iids.UI_Composition_ICompositionBrush);
        return 0;
    }

    int IUI_Xaml_Media_IXamlCompositionBrushBaseProtected_Abi.put_CompositionBrush(IntPtr value)
    {
        if (value != IntPtr.Zero && Shim.UnoOf(value) is not Muc.CompositionBrush) return CompositionStatics.E_INVALIDARG;
        Base.SetValue(Microsoft.UI.Xaml.Media.XamlCompositionBrushBase.CompositionBrushProperty, value == IntPtr.Zero ? null : Shim.UnoOf(value));
        return 0;
    }
}
