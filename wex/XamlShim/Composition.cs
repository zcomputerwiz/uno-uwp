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

/* A key frame whose value is an expression Uno's parser does not take ("a && b", as the Store's buttons have it): it is left out,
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
            if (easing == null) Animation.InsertExpressionKeyFrame(key, text);
            else Animation.InsertExpressionKeyFrame(key, text, easing);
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

/* Visual.RelativeSizeAdjustment and RelativeOffsetAdjustment (a part of the parent's size): Uno has neither. They are kept and read
 * back, and not applied: a visual with only a relative size has none. */
public unsafe partial class UI_Composition_Visual
{
    System.Numerics.Vector2 relativeSize;
    System.Numerics.Vector3 relativeOffset;

    int IUI_Composition_IVisual2_Abi.get_RelativeSizeAdjustment(System.Numerics.Vector2* result) { *result = relativeSize; return 0; }
    int IUI_Composition_IVisual2_Abi.put_RelativeSizeAdjustment(System.Numerics.Vector2 value)
    {
        relativeSize = value;
        if (value != default) Ccw.Log($"Visual.RelativeSizeAdjustment {value}: kept, not applied");
        return 0;
    }

    int IUI_Composition_IVisual2_Abi.get_RelativeOffsetAdjustment(System.Numerics.Vector3* result) { *result = relativeOffset; return 0; }
    int IUI_Composition_IVisual2_Abi.put_RelativeOffsetAdjustment(System.Numerics.Vector3 value)
    {
        relativeOffset = value;
        if (value != default) Ccw.Log($"Visual.RelativeOffsetAdjustment {value}: kept, not applied");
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
