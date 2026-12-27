// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Members of the common controls (the probe's ControlsPage): panels' Children, ItemsControl.Items, TextBox.Text,
// ToggleButton.IsChecked, ScrollViewer's extent, viewport, offset and ChangeView.
using Mux = Microsoft.UI.Xaml;
using UnoControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Controls_Panel
{
    VectorShim? children;

    int IUI_Xaml_Controls_IPanel_Abi.get_Children(IntPtr* result)
    {
        children ??= new VectorShim(new AbiList<Mux.UIElement>(((UnoControls.Panel)UnoObject!).Children), true, "Windows.UI.Xaml.Controls.UIElementCollection");
        *result = Ccw.GetDefault(children);
        return 0;
    }
}

public unsafe partial class UI_Xaml_Controls_ItemsControl
{
    VectorShim? items, groupStyles;

    /* IObservableVector<GroupStyle> over Uno's */
    int IUI_Xaml_Controls_IItemsControl_Abi.get_GroupStyle(IntPtr* result)
    {
        groupStyles ??= new VectorShim(new AbiList<UnoControls.GroupStyle>(((UnoControls.ItemsControl)UnoObject!).GroupStyle),
                                       ("Windows.UI.Xaml.Controls.GroupStyle", Iids.UI_Xaml_Controls_IGroupStyle),
                                       "Windows.Foundation.Collections.IObservableVector`1<Windows.UI.Xaml.Controls.GroupStyle>");
        *result = Ccw.GetDefault(groupStyles);
        return 0;
    }

    int IUI_Xaml_Controls_IItemsControl_Abi.get_Items(IntPtr* result)
    {
        items ??= Boxing.ListOf(((UnoControls.ItemsControl)UnoObject!).Items)!;
        *result = Ccw.GetDefault(items);
        return 0;
    }
}

/* Pivot.SelectedIndex and SelectedItem before the template is applied: Uno's Pivot looks the selection up among its header
 * panel's children as soon as SelectedIndex is set, and throws from Items' methods (and from OnApplyTemplate) while there is
 * no panel (the Calculator's docked panel, filled while its window is narrow). The selection is kept here and handed over
 * once the panel exists. */
public unsafe partial class UI_Xaml_Controls_Pivot
{
    static readonly System.Reflection.FieldInfo? headerPanel =
        typeof(UnoControls.Pivot).GetField("_staticHeader", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    int? pendingIndex;
    bool waiting;

    UnoControls.Pivot Pivot => (UnoControls.Pivot)UnoObject!;
    bool HasHeaders => headerPanel == null || headerPanel.GetValue(Pivot) != null;

    void Select(int index)
    {
        pendingIndex = index;
        if (waiting) return;
        waiting = true;
        Pivot.LayoutUpdated += OnLayoutUpdated;
    }

    void OnLayoutUpdated(object? sender, object e)
    {
        if (!HasHeaders) return;
        Pivot.LayoutUpdated -= OnLayoutUpdated;
        waiting = false;
        if (pendingIndex is not { } index) return;
        pendingIndex = null;
        if (index < Pivot.Items.Count) Pivot.SelectedIndex = index;
    }

    int IUI_Xaml_Controls_IPivot_Abi.get_SelectedIndex(int* result)
    {
        *result = pendingIndex ?? Pivot.SelectedIndex;
        return 0;
    }

    int IUI_Xaml_Controls_IPivot_Abi.put_SelectedIndex(int value)
    {
        if (HasHeaders) { pendingIndex = null; Pivot.SelectedIndex = value; }
        else Select(value);
        return 0;
    }

    int IUI_Xaml_Controls_IPivot_Abi.get_SelectedItem(IntPtr* result)
    {
        *result = Boxing.BoxObject(pendingIndex is { } index ? Pivot.Items.ElementAtOrDefault(index) : Pivot.SelectedItem);
        return 0;
    }

    int IUI_Xaml_Controls_IPivot_Abi.put_SelectedItem(IntPtr value)
    {
        var item = Boxing.UnboxObject(value);
        if (HasHeaders) { pendingIndex = null; Pivot.SelectedItem = item; }
        else if (Pivot.Items.IndexOf(item!) is >= 0 and var index) Select(index);
        return 0;
    }
}

/* DataTemplateSelector's own SelectTemplateCore methods, reached when the application overrides only one of them: none is
 * chosen */
public unsafe partial class UI_Xaml_Controls_DataTemplateSelector
{
    int IUI_Xaml_Controls_IDataTemplateSelectorOverrides_Abi.SelectTemplateCore(IntPtr item, IntPtr container, IntPtr* result) { *result = IntPtr.Zero; return 0; }
    int IUI_Xaml_Controls_IDataTemplateSelectorOverrides2_Abi.SelectTemplateForItemCore(IntPtr item, IntPtr* result) { *result = IntPtr.Zero; return 0; }

    /* asked by the application itself: its own choice, as on Windows, not that of Uno's class under it */
    int IUI_Xaml_Controls_IDataTemplateSelector_Abi.SelectTemplate(IntPtr item, IntPtr container, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (CcwData?.Outer is { } outer && outer != IntPtr.Zero && Ccw.QueryInterface(outer, Iids.UI_Xaml_Controls_IDataTemplateSelectorOverrides, out var own) >= 0)
        {
            int hr = UI_Xaml_Controls_IDataTemplateSelectorOverrides_Call.SelectTemplateCore(own, item, container, result);
            Ccw.ComRelease(own);
            return hr;
        }
        *result = Boxing.BoxAs(((Mux.Controls.DataTemplateSelector)UnoObject!).SelectTemplate(Boxing.UnboxObject(item), (Mux.DependencyObject)Boxing.Unbox(container)!), Iids.UI_Xaml_IDataTemplate);
        return 0;
    }

    int IUI_Xaml_Controls_IDataTemplateSelector2_Abi.SelectTemplateForItem(IntPtr item, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (CcwData?.Outer is { } outer && outer != IntPtr.Zero && Ccw.QueryInterface(outer, Iids.UI_Xaml_Controls_IDataTemplateSelectorOverrides2, out var own) >= 0)
        {
            int hr = UI_Xaml_Controls_IDataTemplateSelectorOverrides2_Call.SelectTemplateForItemCore(own, item, result);
            Ccw.ComRelease(own);
            return hr;
        }
        *result = Boxing.BoxAs(((Mux.Controls.DataTemplateSelector)UnoObject!).SelectTemplate(Boxing.UnboxObject(item)), Iids.UI_Xaml_IDataTemplate);
        return 0;
    }
}

/* the same for StyleSelector (the settings cards of Media Player: SettingsExpander asks its ItemContainerStyleSelector) */
public unsafe partial class UI_Xaml_Controls_StyleSelector
{
    int IUI_Xaml_Controls_IStyleSelectorOverrides_Abi.SelectStyleCore(IntPtr item, IntPtr container, IntPtr* result) { *result = IntPtr.Zero; return 0; }

    int IUI_Xaml_Controls_IStyleSelector_Abi.SelectStyle(IntPtr item, IntPtr container, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (CcwData?.Outer is { } outer && outer != IntPtr.Zero && Ccw.QueryInterface(outer, Iids.UI_Xaml_Controls_IStyleSelectorOverrides, out var own) >= 0)
        {
            int hr = UI_Xaml_Controls_IStyleSelectorOverrides_Call.SelectStyleCore(own, item, container, result);
            Ccw.ComRelease(own);
            return hr;
        }
        *result = Boxing.BoxAs(((Mux.Controls.StyleSelector)UnoObject!).SelectStyle(Boxing.UnboxObject(item), (Mux.DependencyObject)Boxing.Unbox(container)!), Iids.UI_Xaml_IStyle);
        return 0;
    }
}

/* UIElement.KeyboardAccelerators: IVector<KeyboardAccelerator> over Uno's (the Calculator's graph adds its zoom keys) */
public unsafe partial class UI_Xaml_UIElement
{
    VectorShim? accelerators;

    int IUI_Xaml_IUIElement7_Abi.get_KeyboardAccelerators(IntPtr* result)
    {
        accelerators ??= new VectorShim(new AbiList<Mux.Input.KeyboardAccelerator>(((Mux.UIElement)UnoObject!).KeyboardAccelerators),
                                        ("Windows.UI.Xaml.Input.KeyboardAccelerator", Iids.UI_Xaml_Input_IKeyboardAccelerator),
                                        "Windows.Foundation.Collections.IVector`1<Windows.UI.Xaml.Input.KeyboardAccelerator>");
        *result = Ccw.GetDefault(accelerators);
        return 0;
    }
}

/* VisualTreeHelper.FindElementsInHostCoordinates: IIterable<UIElement>, in the order Windows 10 gives (cx-probe session
 * groupstickybutton): the front-most first, an element after those in it. An element counts when the point or rectangle
 * meets it and it can be hit there (a panel without a background cannot, but includeAllElements takes it too), or when
 * one in it counts; one that is not hit test visible never, with all in it. Nothing outside a Clip or a scroller's viewport
 * counts. A point is tested in the element's own space, so a turned element has its own shape; for a rectangle it is the
 * bounds of the turned element (not recorded). Without a subtree it is the window's content. Uno's method goes the other way
 * round, names elements twice and has no rectangle. Every element's transform is computed up to the root: an application that
 * asks at each pointer move over a large tree would want it carried down. */
public unsafe partial class UI_Xaml_Media_VisualTreeHelper_Factory
{
    /* The application's Window is not Uno's, which Uno's method wants; a view has one window, so its popups are those of
     * the current window (BXAML-78). Windows 10 ends the program for a null window; an error is enough here. */
    int IUI_Xaml_Media_IVisualTreeHelperStatics2_Abi.GetOpenPopups(IntPtr window, IntPtr* result)
    {
        if (window == IntPtr.Zero) return unchecked((int)0x80070057);   /* E_INVALIDARG */
        *result = Popups(UI_Xaml_Window.RootOf(Mux.Window.Current));
        return 0;
    }

    int IUI_Xaml_Media_IVisualTreeHelperStatics3_Abi.GetOpenPopupsForXamlRoot(IntPtr xamlRoot, IntPtr* result)
    {
        if (Shim.UnoOf(xamlRoot) is not Mux.XamlRoot root) return unchecked((int)0x80070057);
        *result = Popups(root);
        return 0;
    }

    static IntPtr Popups(Mux.XamlRoot? root) => VectorShim.View(new AbiList<Mux.Controls.Primitives.Popup>(
        root != null ? Mux.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root).ToArray() : []),
        ("Windows.UI.Xaml.Controls.Primitives.Popup", Iids.UI_Xaml_Controls_Primitives_IPopup));

    static readonly Guid elements = PInterface.Iid($"pinterface({{faa585ea-6214-4217-afda-7f46de5869b3}};rc(Windows.UI.Xaml.UIElement;{Iids.UI_Xaml_IUIElement:B}))");

    internal static List<Mux.UIElement> Hits(Windows.Foundation.Rect area, Mux.UIElement? subtree, bool all)
    {
        var found = new List<Mux.UIElement>();
        if (subtree != null) Visit(subtree);
        return found;

        bool Meets(Mux.UIElement e, Windows.Foundation.Rect own, Mux.Media.Transform? more = null)
        {
            var toRoot = e.TransformToVisual(null);
            if (area.Width == 0 && area.Height == 0)
            {
                /* TransformPoint: Uno's TryTransform answers false for the identity */
                if (toRoot.Inverse is not { } back) return false;
                var p = back.TransformPoint(new(area.X, area.Y));
                if (more != null)
                {
                    if (more.Inverse is not { } undo) return false;
                    p = undo.TransformPoint(p);
                }
                return p.X >= own.X && p.Y >= own.Y && p.X < own.X + own.Width && p.Y < own.Y + own.Height;
            }
            var r = toRoot.TransformBounds(more?.TransformBounds(own) ?? own);
            return r.Width > 0 && r.Height > 0 && area.X < r.X + r.Width && area.Y < r.Y + r.Height && area.X + area.Width >= r.X && area.Y + area.Height >= r.Y;
        }

        bool Visit(Mux.UIElement e)
        {
            if (e.Visibility != Mux.Visibility.Visible || !e.IsHitTestVisible) return false;
            var size = new Windows.Foundation.Rect(0, 0, e.ActualSize.X, e.ActualSize.Y);
            /* what is clipped away is not there */
            if (e.Clip is { } clip && !Meets(e, clip.Rect, clip.Transform) || e is UnoControls.ScrollContentPresenter && !Meets(e, size)) return false;
            var inside = false;
            var children = Enumerable.Range(0, Mux.Media.VisualTreeHelper.GetChildrenCount(e))
                .Select(n => Mux.Media.VisualTreeHelper.GetChild(e, n)).OfType<Mux.UIElement>().Reverse().OrderByDescending(UnoControls.Canvas.GetZIndex);
            foreach (var child in children.ToList()) inside |= Visit(child);
            if (!inside && !(Meets(e, size) && (all || e.IsViewHit()))) return false;
            found.Add(e);
            return true;
        }
    }

    static int Found(Windows.Foundation.Rect area, IntPtr subtree, bool all, IntPtr* result)
    {
        var tree = subtree == IntPtr.Zero ? UI_Xaml_Window.Current?.Content : Shim.UnoOf(subtree) as Mux.UIElement;
        *result = Ccw.Get(new VectorShim(new AbiList<Mux.UIElement>(Hits(area, tree, all)), true, "Windows.Foundation.Collections.IIterable`1<Windows.UI.Xaml.UIElement>"), elements);
        return 0;
    }

    static Windows.Foundation.Rect At(Foundation_Point p) => new(p.X, p.Y, 0, 0);
    static Windows.Foundation.Rect In(Foundation_Rect r) => new(r.X, r.Y, r.Width, r.Height);

    int IUI_Xaml_Media_IVisualTreeHelperStatics_Abi.FindElementsInHostCoordinatesPoint(Foundation_Point point, IntPtr subtree, IntPtr* result) =>
        Found(At(point), subtree, false, result);
    int IUI_Xaml_Media_IVisualTreeHelperStatics_Abi.FindElementsInHostCoordinatesRect(Foundation_Rect rect, IntPtr subtree, IntPtr* result) =>
        Found(In(rect), subtree, false, result);
    int IUI_Xaml_Media_IVisualTreeHelperStatics_Abi.FindAllElementsInHostCoordinatesPoint(Foundation_Point point, IntPtr subtree, byte all, IntPtr* result) =>
        Found(At(point), subtree, all != 0, result);
    int IUI_Xaml_Media_IVisualTreeHelperStatics_Abi.FindAllElementsInHostCoordinatesRect(Foundation_Rect rect, IntPtr subtree, byte all, IntPtr* result) =>
        Found(In(rect), subtree, all != 0, result);
}

/* MenuFlyout.Items: a MenuFlyoutItemBaseCollection, IVector<MenuFlyoutItemBase> over Uno's */
public unsafe partial class UI_Xaml_Controls_MenuFlyout
{
    VectorShim? items;

    int IUI_Xaml_Controls_IMenuFlyout_Abi.get_Items(IntPtr* result)
    {
        items ??= new VectorShim(new AbiList<UnoControls.MenuFlyoutItemBase>(((UnoControls.MenuFlyout)UnoObject!).Items),
                                 ("Windows.UI.Xaml.Controls.MenuFlyoutItemBase", Iids.UI_Xaml_Controls_IMenuFlyoutItemBase),
                                 "Windows.UI.Xaml.Controls.MenuFlyoutItemBaseCollection");
        *result = Ccw.GetDefault(items);
        return 0;
    }
}

/* CommandBar.PrimaryCommands and SecondaryCommands: IObservableVector<ICommandBarElement> over Uno's collections */
public unsafe partial class UI_Xaml_Controls_CommandBar
{
    VectorShim? primary, secondary;

    static VectorShim Commands(IList<UnoControls.ICommandBarElement> list) =>
        new(new AbiList<UnoControls.ICommandBarElement>(list), ("", Iids.UI_Xaml_Controls_ICommandBarElement),
            "Windows.UI.Xaml.Controls.CommandBarElementCollection");

    int IUI_Xaml_Controls_ICommandBar_Abi.get_PrimaryCommands(IntPtr* result)
    {
        primary ??= Commands(((UnoControls.CommandBar)UnoObject!).PrimaryCommands);
        *result = Ccw.GetDefault(primary);
        return 0;
    }

    int IUI_Xaml_Controls_ICommandBar_Abi.get_SecondaryCommands(IntPtr* result)
    {
        secondary ??= Commands(((UnoControls.CommandBar)UnoObject!).SecondaryCommands);
        *result = Ccw.GetDefault(secondary);
        return 0;
    }
}

public unsafe partial class UI_Xaml_Controls_TextBox
{
    int IUI_Xaml_Controls_ITextBox_Abi.get_Text(IntPtr* result)
    {
        *result = HString.Create(((UnoControls.TextBox)UnoObject!).Text ?? "");
        return 0;
    }
}

public unsafe partial class UI_Xaml_Controls_Primitives_ToggleButton
{
    /* IReference<bool>: Wine's boxed Boolean */
    int IUI_Xaml_Controls_Primitives_IToggleButton_Abi.get_IsChecked(IntPtr* result)
    {
        var value = ((UnoControls.Primitives.ToggleButton)UnoObject!).IsChecked;
        *result = value is bool b ? Boxing.Box(b) : IntPtr.Zero;
        return 0;
    }
}

public unsafe partial class UI_Xaml_Controls_ScrollViewer
{
    UnoControls.ScrollViewer Viewer => (UnoControls.ScrollViewer)UnoObject!;

    int IUI_Xaml_Controls_IScrollViewer_Abi.get_ExtentHeight(double* result) { *result = Viewer.ExtentHeight; return 0; }
    int IUI_Xaml_Controls_IScrollViewer_Abi.get_ViewportHeight(double* result) { *result = Viewer.ViewportHeight; return 0; }
    int IUI_Xaml_Controls_IScrollViewer_Abi.get_VerticalOffset(double* result) { *result = Viewer.VerticalOffset; return 0; }

    int IUI_Xaml_Controls_IScrollViewer2_Abi.ChangeView(IntPtr horizontal, IntPtr vertical, IntPtr zoom, byte* result)
    {
        *result = (byte)(Viewer.ChangeView(Boxing.UnboxDouble(horizontal), Boxing.UnboxDouble(vertical),
                                           (float?)Boxing.UnboxDouble(zoom)) ? 1 : 0);
        return 0;
    }

    int IUI_Xaml_Controls_IScrollViewer2_Abi.ChangeViewWithOptionalAnimation(IntPtr horizontal, IntPtr vertical, IntPtr zoom,
                                                                             byte disableAnimation, byte* result)
    {
        *result = (byte)(Viewer.ChangeView(Boxing.UnboxDouble(horizontal), Boxing.UnboxDouble(vertical),
                                           (float?)Boxing.UnboxDouble(zoom), disableAnimation != 0) ? 1 : 0);
        return 0;
    }
}

/* CalendarDatePicker's dates are Windows.Foundation.DateTime (100 ns ticks since 1601, UTC) here, DateTimeOffset in Uno */
public unsafe partial class UI_Xaml_Controls_CalendarDatePicker
{
    static DateTimeOffset ToDate(long ticks) => Boxing.FromDateTime(ticks).ToUniversalTime();
    static long FromDate(DateTimeOffset date) => Boxing.ToDateTime(date);

    Microsoft.UI.Xaml.Controls.CalendarDatePicker Picker => (Microsoft.UI.Xaml.Controls.CalendarDatePicker)UnoObject!;

    int IUI_Xaml_Controls_ICalendarDatePicker_Abi.get_MinDate(long* result) { *result = FromDate(Picker.MinDate); return 0; }
    int IUI_Xaml_Controls_ICalendarDatePicker_Abi.put_MinDate(long value) { Picker.MinDate = ToDate(value); return 0; }
    int IUI_Xaml_Controls_ICalendarDatePicker_Abi.get_MaxDate(long* result) { *result = FromDate(Picker.MaxDate); return 0; }
    int IUI_Xaml_Controls_ICalendarDatePicker_Abi.put_MaxDate(long value) { Picker.MaxDate = ToDate(value); return 0; }
}

/* ThemeShadow.Receivers: the elements that show the shadow (Uno's weak collection) */
public unsafe partial class UI_Xaml_Media_ThemeShadow
{
    VectorShim? receivers;

    int IUI_Xaml_Media_IThemeShadow_Abi.get_Receivers(IntPtr* result)
    {
        receivers ??= new VectorShim(new AbiList<Mux.UIElement>(((Mux.Media.ThemeShadow)UnoObject!).Receivers), true, "Windows.UI.Xaml.UIElementWeakCollection");
        *result = Ccw.GetDefault(receivers);
        return 0;
    }
}

/* UIElement.Translation (IUIElement9): a Vector3 the generator leaves out */
public unsafe partial class UI_Xaml_UIElement
{
    int IUI_Xaml_IUIElement9_Abi.get_Translation(System.Numerics.Vector3* result)
    {
        *result = ((Mux.UIElement)UnoObject!).Translation;
        return 0;
    }

    int IUI_Xaml_IUIElement9_Abi.put_Translation(System.Numerics.Vector3 value)
    {
        ((Mux.UIElement)UnoObject!).Translation = value;
        return 0;
    }

    int IUI_Xaml_IUIElement9_Abi.StartAnimation(IntPtr animation)
    {
        var uno = Boxing.Unbox(animation);
        try { Reflect.Call(this, "StartAnimation", [uno]); }
        catch (Exception e) when (UI_Composition_CompositionAnimation.LeftOut(uno, $"{UnoObject!.GetType().Name}.{(uno == null ? "" : UI_Composition_CompositionAnimation.TargetOf(uno))}", e)) { }
        return 0;
    }
}

/* Uno's ProgressRing is both Windows.UI.Xaml's and WinUI 2's; FindShimType serves WinUI 2's, which then answers for
 * Windows.UI.Xaml's interface too */
public partial class Microsoft_UI_Xaml_Controls_ProgressRing : IUI_Xaml_Controls_IProgressRing_Abi
{
}

/* InkCanvas.InkPresenter: Wine's presenter (a native object), the same one each time */
public unsafe partial class UI_Xaml_Controls_InkCanvas
{
    int IUI_Xaml_Controls_IInkCanvas_Abi.get_InkPresenter(IntPtr* result)
    {
        IntPtr presenter = ((UnoControls.InkCanvas)UnoObject!).NativeInkPresenter;
        if (presenter != IntPtr.Zero) System.Runtime.InteropServices.Marshal.AddRef(presenter);
        *result = presenter;
        return 0;
    }
}

/* TabView.TabItems: with a template the items of the list in it, an ItemCollection */
public unsafe partial class Microsoft_UI_Xaml_Controls_TabView
{
    int IMicrosoft_UI_Xaml_Controls_ITabView_Abi.get_TabItems(IntPtr* result)
    {
        *result = Boxing.VectorOfObjects(((UnoControls.TabView)UnoObject!).TabItems);
        return 0;
    }
}
