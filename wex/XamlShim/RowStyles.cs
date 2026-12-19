// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The default styles of the rows of a ListView and a GridView. Uno's draw a row with ListViewItemPresenter, whose class in
// Uno only shows the content: no padding, no colours, and nothing between and beside the content that takes a click, so a
// click there selects nothing. Uno also has the same rows made of ordinary elements, as Windows has (ListViewItemExpanded,
// GridViewItemExpanded); its WinUI 2 styles use that one for ListViewItem.
// Themes/UwpGeneric.xaml gives them to rows without a style of the application's own; these here are for rows whose style
// sets only some properties: the rest, the template included, comes from the default style.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace XamlShim.Abi;

sealed class RowStyles : Uno.UI.IXamlResourceDictionaryProvider
{
    readonly Type type;
    readonly Style style;

    RowStyles(Type type, Style style) { this.type = type; this.style = style; }

    public ResourceDictionary GetResourceDictionary() => new() { [type] = style };

    /* after Uno has registered its own, before any row is made and before the application's resources are there: a style of
     * the application with the same key is never a default style */
    public static void Register(ResourceDictionary system)
    {
        foreach (var type in new[] { typeof(ListViewItem), typeof(GridViewItem) })
            Style.RegisterDefaultStyleForType(type, new RowStyles(type, (Style)system[type]));
    }
}

/* The rows of a list that neither selects nor takes clicks do not react to the pointer. Uno has the rule in a method that
 * never runs, so its rows light up; ListViewItemPresenter, which has no such states in Uno, never showed it. */
public sealed partial class RowStates : VisualStateManager
{
    protected override bool GoToStateCore(Control control, FrameworkElement templateRoot, string stateName, VisualStateGroup group, VisualState state, bool useTransitions)
    {
        if (group?.Name == "CommonStates" && ItemsControl.ItemsControlFromItemContainer(control) is ListViewBase { SelectionMode: ListViewSelectionMode.None, IsItemClickEnabled: false } &&
            group.States.FirstOrDefault(s => s.Name == "Normal") is { } normal)
        {
            state = normal;
            stateName = "Normal";
        }
        var done = base.GoToStateCore(control, templateRoot, stateName, group, state, useTransitions);
        if (done) PressAnimations.Run(control, templateRoot, state);
        return done;
    }
}

/* The pressed look of a row (BXAML-30). The rows' templates press their content with PointerDownThemeAnimation and let it go
 * with PointerUpThemeAnimation; Uno has neither (its classes are stubs), so a pressed tile kept its size and its translucent
 * pressed outline lay over the content instead of the row's background. Ported from WinUI (ThemeAnimations.cpp,
 * PointerAnimationUsingKeyFrames.cpp; microsoft-ui-xaml, MIT): the target is scaled about its centre by 1 - 0.03 * p, where p is
 * 1 - (|x - 0.5| + |y - 0.5|) for the press's position normalized to the target (1 at the centre, by keyboard as well); the
 * scale returns to 1 after 150 ms, in 200 ms, on WinUI's curve, and the transform is removed then. WinUI also tilts the target
 * towards the press with a PlaneProjection; that part is not here (none at the centre). */
static class PressAnimations
{
    sealed class Press(ScaleTransform scale) { public ScaleTransform Scale = scale; public Microsoft.UI.Xaml.Media.Animation.Storyboard? Release; }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, Press> pressed = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> watching = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, WeakReference<UIElement>> current = new();
    const double MaxScale = 0.97;

    public static void Run(Control control, FrameworkElement templateRoot, VisualState? state)
    {
        if (state?.Storyboard is not { } storyboard) return;
        foreach (var timeline in storyboard.Children)
        {
            var down = timeline is Microsoft.UI.Xaml.Media.Animation.PointerDownThemeAnimation;
            if (!down && timeline is not Microsoft.UI.Xaml.Media.Animation.PointerUpThemeAnimation) continue;
            var name = down ? ((Microsoft.UI.Xaml.Media.Animation.PointerDownThemeAnimation)timeline).TargetName
                            : ((Microsoft.UI.Xaml.Media.Animation.PointerUpThemeAnimation)timeline).TargetName;
            if (string.IsNullOrEmpty(name)) name = Microsoft.UI.Xaml.Media.Animation.Storyboard.GetTargetName(timeline);
            if (string.IsNullOrEmpty(name) || templateRoot.FindName(name) is not UIElement target) continue;
            if (down) Down(control, target);
            else Up(target);
        }
    }

    static void Down(Control control, UIElement target)
    {
        if (!pressed.TryGetValue(target, out var press))
        {
            /* never over a transform of the application's own */
            if (target.RenderTransform != null) return;
            press = new Press(new ScaleTransform());
            pressed.Add(target, press);
        }
        press.Release?.Stop();
        press.Release = null;
        target.RenderTransform = press.Scale;
        Scale(target, press.Scale, 1.0);
        /* the class handler sets the state before the press reaches handlers; this one, after it, has the position */
        /* the target of this press: a template applied again has another one */
        current.AddOrUpdate(control, new WeakReference<UIElement>(target));
        if (!watching.TryGetValue(control, out _))
        {
            watching.Add(control, true);
            control.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((sender, e) =>
            {
                if (sender is Control c && current.TryGetValue(c, out var weak) && weak.TryGetTarget(out var now) &&
                    pressed.TryGetValue(now, out var p) && now.RenderTransform == p.Scale && now.ActualSize is { X: > 0, Y: > 0 } size)
                {
                    var at = e.GetCurrentPoint(now).Position;
                    double x = Math.Clamp(at.X / size.X, 0, 1), y = Math.Clamp(at.Y / size.Y, 0, 1);
                    Scale(now, p.Scale, 1 - (Math.Abs(x - 0.5) + Math.Abs(y - 0.5)));
                }
            }), true);
        }
    }

    static void Scale(UIElement target, ScaleTransform scale, double progress)
    {
        scale.CenterX = target.ActualSize.X / 2;
        scale.CenterY = target.ActualSize.Y / 2;
        scale.ScaleX = scale.ScaleY = 1 - (1 - MaxScale) * Math.Clamp(progress, 0, 1);
    }

    static void Up(UIElement target)
    {
        if (!pressed.TryGetValue(target, out var press) || target.RenderTransform != press.Scale || press.Release != null) return;
        var release = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        foreach (var property in new[] { "ScaleX", "ScaleY" })
        {
            var frames = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(150) };
            frames.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.SplineDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(200), Value = 1,
                KeySpline = new Microsoft.UI.Xaml.Media.Animation.KeySpline { ControlPoint1 = new(0.1, 0.25), ControlPoint2 = new(0.75, 0.9) },
            });
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(frames, press.Scale);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(frames, property);
            release.Children.Add(frames);
        }
        release.Completed += (_, _) =>
        {
            if (press.Release != release) return;
            press.Release = null;
            if (target.RenderTransform == press.Scale) target.RenderTransform = null;
            press.Scale.ScaleX = press.Scale.ScaleY = 1;
        };
        press.Release = release;
        release.Begin();
    }
}
