// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The keyboard focus rectangle when the focused element only changes its focus state (BXAML-31). WinUI redraws the system
// focus visual with every frame (FocusManager::UpdateFocusRect from the render walk; microsoft-ui-xaml, MIT); Uno updates
// it only when the focus moves to another element. When the element that has the focus gets it again in another state
// (a GridView's arrow key: the tile that the selection made focused by pointer, then by keyboard), FocusManager.SetFocusedElement
// takes the branch for the same element, which updates FocusState and raises GotFocus but leaves the rectangle as it was:
// hidden. Here each GotFocus asks the element's focus manager for UpdateFocusRect once the state has settled.
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace XamlShim.Abi;

static class FocusRect
{
    const BindingFlags Inner = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly MethodInfo? managerOf = typeof(UIElement).Assembly.GetType("Uno.UI.Xaml.Core.VisualTree")?
        .GetMethod("GetFocusManagerForElement", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
    static readonly MethodInfo? update = typeof(FocusManager).GetMethod("UpdateFocusRect", Inner, [typeof(FocusNavigationDirection), typeof(bool)]);
    static readonly FieldInfo? rectManager = typeof(FocusManager).GetField("_focusRectManager", Inner);
    static readonly FieldInfo? visualField = rectManager?.FieldType.GetField("_focusVisual", Inner);
    static readonly PropertyInfo? targetOf = typeof(Control).GetProperty("FocusTargetDescendant", Inner);
    static readonly MethodInfo? isSet = typeof(DependencyObjectExtensions).GetMethod("IsDependencyPropertySet",
        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, [typeof(DependencyObject), typeof(DependencyProperty)]);

    /* Uno's internal members used here, as expected; Missing names those not found so (a self-test checks it) */
    internal static readonly string Missing = string.Join(", ", new[]
    {
        managerOf == null || managerOf.ReturnType != typeof(FocusManager) ? "VisualTree.GetFocusManagerForElement as FocusManager" : null,
        update == null ? "FocusManager.UpdateFocusRect(FocusNavigationDirection, bool)" : null,
        visualField == null || !typeof(Control).IsAssignableFrom(visualField.FieldType) ? "FocusManager._focusRectManager._focusVisual as a Control" : null,
        targetOf == null || targetOf.PropertyType != typeof(UIElement) ? "Control.FocusTargetDescendant as UIElement" : null,
        isSet == null || isSet.ReturnType != typeof(bool) ? "DependencyObjectExtensions.IsDependencyPropertySet as bool" : null,
    }.Where(m => m != null));

    /* the focus visual's brushes and thicknesses, primary (outer border) and secondary (inner border), each from the template's
       focus target when set there, else from the focused element: WinUI's CFrameworkElement::GetPropertiesForFocusVisualType
       and FixValueGetterForPropertyNoRef (framework.cpp; microsoft-ui-xaml, MIT). Uno's SystemFocusVisual binds the focused
       element's only, so a GridViewItem's selected focus (2 px of the selection colour, set on ContentBorder) was 1 px grey */
    static readonly (DependencyProperty Source, bool Inner, DependencyProperty Target)[] parts =
    [
        (FrameworkElement.FocusVisualPrimaryBrushProperty, false, Border.BorderBrushProperty),
        (FrameworkElement.FocusVisualPrimaryThicknessProperty, false, Border.BorderThicknessProperty),
        (FrameworkElement.FocusVisualSecondaryBrushProperty, true, Border.BorderBrushProperty),
        (FrameworkElement.FocusVisualSecondaryThicknessProperty, true, Border.BorderThicknessProperty),
    ];
    /* the focus target whose changes re-apply them, and the visual's values set over its bindings */
    static readonly List<(DependencyObject, DependencyProperty, long)> watched = [];
    static readonly List<(Border Border, DependencyProperty Property, DependencyProperty Source, Control Visual)> overridden = [];

    /* the element whose values the visual holds */
    static UIElement? owner;
    static bool hooked, told;

    public static void Hook()
    {
        if (hooked) return;
        hooked = true;
        if (Missing.Length != 0) { Ccw.Log($"focus rectangle: not kept up to date, missing {Missing}"); return; }
        FocusManager.GotFocus += (_, e) =>
        {
            /* the element that keeps the focus keeps its values until Refresh sets them again: no frame with the bound ones */
            if (e.NewFocusedElement is not UIElement element) { Reset(); return; }
            if (!ReferenceEquals(element, owner)) Reset();
            /* after the handlers: the same element's branch raises GotFocus before it updates FocusState */
            element.DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Refresh(element));
        };
        /* focus that goes nowhere: no element's values stay on the visual, no old target keeps calling */
        FocusManager.LostFocus += (_, _) => Reset();
    }

    /* the visual back on Uno's bindings (the focused element's own values), the old target's callbacks off */
    static void Reset()
    {
        try
        {
            foreach (var (o, p, token) in watched) o.UnregisterPropertyChangedCallback(p, token);
            watched.Clear();
            foreach (var (border, property, source, visual) in overridden)
                border.SetBinding(property, new Microsoft.UI.Xaml.Data.Binding
                {
                    Path = new PropertyPath("FocusedElement." + source switch
                    {
                        _ when source == FrameworkElement.FocusVisualPrimaryBrushProperty => "FocusVisualPrimaryBrush",
                        _ when source == FrameworkElement.FocusVisualPrimaryThicknessProperty => "FocusVisualPrimaryThickness",
                        _ when source == FrameworkElement.FocusVisualSecondaryBrushProperty => "FocusVisualSecondaryBrush",
                        _ => "FocusVisualSecondaryThickness",
                    }),
                    Source = visual,
                });
            overridden.Clear();
            owner = null;
        }
        catch (Exception e)
        {
            if (!told) Ccw.Log($"focus rectangle: not reset: {e.GetType().Name} {e.Message}");
            told = true;
        }
    }

    static void Refresh(UIElement element)
    {
        try
        {
            if (FocusManager.GetFocusedElement(element.XamlRoot) != element) return;
            var parameters = managerOf!.GetParameters();
            var manager = managerOf.Invoke(null, parameters.Length == 2 ? [element, parameters[1].DefaultValue] : [element]);
            if (manager == null) return;
            update!.Invoke(manager, [FocusNavigationDirection.None, false]);
            Properties(element, rectManager!.GetValue(manager) is { } r ? visualField!.GetValue(r) as Control : null);
        }
        catch (Exception e)
        {
            if (!told) Ccw.Log($"focus rectangle: not updated: {e.GetType().Name} {e.Message}");
            told = true;
        }
    }

    static void Properties(UIElement element, Control? visual)
    {
        Reset();
        if (visual == null || element is not FrameworkElement focused) return;
        /* without a focus target Uno's bindings give the focused element's values, which is WinUI's rule then */
        var target = element is Control control && targetOf!.GetValue(control) is FrameworkElement t && t != element ? t : null;
        if (target == null) return;
        if (visual.Template == null || VisualTreeHelper.GetChildrenCount(visual) == 0) visual.ApplyTemplate();
        if (VisualTreeHelper.GetChildrenCount(visual) == 0 || VisualTreeHelper.GetChild(visual, 0) is not Border outer || outer.Child is not Border inner) return;
        void Apply()
        {
            foreach (var (source, isInner, property) in parts)
            {
                var from = (bool)isSet!.Invoke(null, [target, source])! ? target : focused;
                (isInner ? inner : outer).SetValue(property, from.GetValue(source));
            }
        }
        Apply();
        foreach (var (source, isInner, property) in parts) overridden.Add((isInner ? inner : outer, property, source, visual));
        owner = element;
        /* a state of the template that changes them while the element keeps the focus (selected by Space) */
        foreach (var (source, _, _) in parts)
            watched.Add((target, source, target.RegisterPropertyChangedCallback(source, (_, _) => Apply())));
    }
}
