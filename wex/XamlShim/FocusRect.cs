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
    static readonly List<(DependencyObject, DependencyProperty, long)> watched = [];

    static bool hooked, told;

    public static void Hook()
    {
        if (hooked) return;
        hooked = true;
        if (Missing.Length != 0) { Ccw.Log($"focus rectangle: not kept up to date, missing {Missing}"); return; }
        FocusManager.GotFocus += (_, e) =>
        {
            if (e.NewFocusedElement is not UIElement element) return;
            /* after the handlers: the same element's branch raises GotFocus before it updates FocusState */
            element.DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Refresh(element));
        };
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
        foreach (var (o, p, token) in watched) o.UnregisterPropertyChangedCallback(p, token);
        watched.Clear();
        if (visual == null || element is not FrameworkElement focused) return;
        if (visual.Template == null || VisualTreeHelper.GetChildrenCount(visual) == 0) visual.ApplyTemplate();
        if (VisualTreeHelper.GetChildrenCount(visual) == 0 || VisualTreeHelper.GetChild(visual, 0) is not Border outer || outer.Child is not Border inner) return;
        var target = element is Control control && targetOf!.GetValue(control) is FrameworkElement t && t != element ? t : null;
        void Apply()
        {
            foreach (var (source, isInner, property) in parts)
            {
                var from = target != null && (bool)isSet!.Invoke(null, [target, source])! ? target : focused;
                (isInner ? inner : outer).SetValue(property, from.GetValue(source));
            }
        }
        Apply();
        /* a state of the template that changes them while the element keeps the focus (selected by Space) */
        if (target != null)
            foreach (var (source, _, _) in parts)
                watched.Add((target, source, target.RegisterPropertyChangedCallback(source, (_, _) => Apply())));
    }
}
