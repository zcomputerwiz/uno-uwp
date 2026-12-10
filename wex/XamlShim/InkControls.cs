// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Stand-ins for the ink controls of Windows.UI.Xaml.Controls, which Uno does not have (BNPAD-29): an application's
// compiled XAML that names InkCanvas or InkToolbar loads, and its code's casts to the controls' interfaces succeed.
// Properties keep their values; there is no inking (InkCanvas.InkPresenter is null). The XAML reader finds them by their
// CLR names in a presentation namespace; the generated shim classes (classes.txt) serve them to the application. Each
// class logs a FIXME the first time one is made, so a log shows which ink controls an application reached.
using System.Collections.Concurrent;
using Mux = Microsoft.UI.Xaml;

namespace Microsoft.UI.Xaml.Controls;

static class InkFixme
{
    static readonly ConcurrentDictionary<Type, bool> seen = new();

    public static void Once(object control)
    {
        if (seen.TryAdd(control.GetType(), true))
            XamlShim.Abi.Ccw.Log($"FIXME: Windows.UI.Xaml.Controls.{control.GetType().Name} is a stand-in without ink (BNPAD-29)");
    }
}

public enum InkToolbarInitialControls { All = 0, None = 1, PensOnly = 2, AllExceptPens = 3 }
public enum InkToolbarButtonFlyoutPlacement { Auto = 0, Top = 1, Bottom = 2, Left = 3, Right = 4 }
public enum InkToolbarTool { BallpointPen = 0, Pencil = 1, Highlighter = 2, Eraser = 3, CustomPen = 4, CustomTool = 5 }
public enum InkToolbarToggle { Ruler = 0, Custom = 1 }

/* a surface for ink: a panel without children of its own */
public class InkCanvas : Grid
{
    public InkCanvas() => InkFixme.Once(this);

    [global::System.Runtime.InteropServices.DllImport("windows.ui.input.inking.dll")]
    static extern unsafe int WineInkCreatePresenter(IntPtr* presenter);

    IntPtr presenter;

    ~InkCanvas()
    {
        if (presenter != IntPtr.Zero) global::System.Runtime.InteropServices.Marshal.Release(presenter);
    }

    /* Windows.UI.Input.Inking.InkPresenter, the same one each time: Wine's, which keeps its settings and has no ink
     * input. A reference to it is IntPtr.Zero if Wine has none. */
    public unsafe IntPtr NativeInkPresenter
    {
        get
        {
            if (presenter == IntPtr.Zero)
            {
                IntPtr created = IntPtr.Zero;
                try
                {
                    if (WineInkCreatePresenter(&created) < 0) created = IntPtr.Zero;
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                {
                    XamlShim.Abi.Ccw.Log($"FIXME: no InkPresenter for InkCanvas ({ex.GetType().Name})");
                }
                if (created != IntPtr.Zero && Interlocked.CompareExchange(ref presenter, created, IntPtr.Zero) != IntPtr.Zero)
                    global::System.Runtime.InteropServices.Marshal.Release(created);
            }
            return presenter;
        }
    }
}

/* the toolbar: its buttons in a row */
public class InkToolbar : StackPanel
{
    public InkToolbar()
    {
        InkFixme.Once(this);
        Orientation = Orientation.Horizontal;
    }

    static Mux.DependencyProperty Register<T>(string name, T value) =>
        Mux.DependencyProperty.Register(name, typeof(T), typeof(InkToolbar), new Mux.PropertyMetadata(value));

    public static Mux.DependencyProperty InitialControlsProperty { get; } = Register("InitialControls", InkToolbarInitialControls.All);
    public static Mux.DependencyProperty ActiveToolProperty { get; } = Register<InkToolbarToolButton?>("ActiveTool", null);
    public static Mux.DependencyProperty InkDrawingAttributesProperty { get; } = Register<object?>("InkDrawingAttributes", null);
    public static Mux.DependencyProperty IsRulerButtonCheckedProperty { get; } = Register("IsRulerButtonChecked", false);
    public static Mux.DependencyProperty TargetInkCanvasProperty { get; } = Register<InkCanvas?>("TargetInkCanvas", null);
    public static Mux.DependencyProperty IsStencilButtonCheckedProperty { get; } = Register("IsStencilButtonChecked", false);
    public static Mux.DependencyProperty ButtonFlyoutPlacementProperty { get; } = Register("ButtonFlyoutPlacement", InkToolbarButtonFlyoutPlacement.Auto);
    public static Mux.DependencyProperty TargetInkPresenterProperty { get; } = Register<object?>("TargetInkPresenter", null);

    public InkToolbarInitialControls InitialControls { get => (InkToolbarInitialControls)GetValue(InitialControlsProperty); set => SetValue(InitialControlsProperty, value); }
    public InkToolbarToolButton? ActiveTool { get => (InkToolbarToolButton?)GetValue(ActiveToolProperty); set => SetValue(ActiveToolProperty, value); }
    public object? InkDrawingAttributes => GetValue(InkDrawingAttributesProperty);
    public bool IsRulerButtonChecked { get => (bool)GetValue(IsRulerButtonCheckedProperty); set => SetValue(IsRulerButtonCheckedProperty, value); }
    public InkCanvas? TargetInkCanvas { get => (InkCanvas?)GetValue(TargetInkCanvasProperty); set => SetValue(TargetInkCanvasProperty, value); }
    public bool IsStencilButtonChecked { get => (bool)GetValue(IsStencilButtonCheckedProperty); set => SetValue(IsStencilButtonCheckedProperty, value); }
    public InkToolbarButtonFlyoutPlacement ButtonFlyoutPlacement { get => (InkToolbarButtonFlyoutPlacement)GetValue(ButtonFlyoutPlacementProperty); set => SetValue(ButtonFlyoutPlacementProperty, value); }
    public object? TargetInkPresenter { get => GetValue(TargetInkPresenterProperty); set => SetValue(TargetInkPresenterProperty, value); }

    /* raised by nothing: there is no inking */
#pragma warning disable CS0067
    public event global::Windows.Foundation.TypedEventHandler<InkToolbar, object?>? ActiveToolChanged;
    public event global::Windows.Foundation.TypedEventHandler<InkToolbar, object?>? InkDrawingAttributesChanged;
    public event global::Windows.Foundation.TypedEventHandler<InkToolbar, object?>? EraseAllClicked;
    public event global::Windows.Foundation.TypedEventHandler<InkToolbar, object?>? IsRulerButtonCheckedChanged;
    public event global::Windows.Foundation.TypedEventHandler<InkToolbar, object?>? IsStencilButtonCheckedChanged;
#pragma warning restore CS0067

    /* the toolbar's button of that kind, when the XAML gave it one */
    public InkToolbarToolButton? GetToolButton(InkToolbarTool tool) => Children.OfType<InkToolbarToolButton>().FirstOrDefault(b => b.ToolKind == tool);
    public InkToolbarToggleButton? GetToggleButton(InkToolbarToggle tool) => Children.OfType<InkToolbarToggleButton>().FirstOrDefault(b => b.ToggleKind == tool);
}

/* a tool of the toolbar: one of a group, like Windows' (a RadioButton) */
public class InkToolbarToolButton : RadioButton
{
    public InkToolbarToolButton() => InkFixme.Once(this);

    public static Mux.DependencyProperty IsExtensionGlyphShownProperty { get; } =
        Mux.DependencyProperty.Register("IsExtensionGlyphShown", typeof(bool), typeof(InkToolbarToolButton), new Mux.PropertyMetadata(false));

    public virtual InkToolbarTool ToolKind => InkToolbarTool.CustomTool;
    public bool IsExtensionGlyphShown { get => (bool)GetValue(IsExtensionGlyphShownProperty); set => SetValue(IsExtensionGlyphShownProperty, value); }
}

public class InkToolbarPenButton : InkToolbarToolButton
{
    static Mux.DependencyProperty Register<T>(string name, T value) =>
        Mux.DependencyProperty.Register(name, typeof(T), typeof(InkToolbarPenButton), new Mux.PropertyMetadata(value));

    public static Mux.DependencyProperty PaletteProperty { get; } = Register<IList<Mux.Media.Brush>?>("Palette", null);
    public static Mux.DependencyProperty MinStrokeWidthProperty { get; } = Register("MinStrokeWidth", 1.0);
    public static Mux.DependencyProperty MaxStrokeWidthProperty { get; } = Register("MaxStrokeWidth", 24.0);
    public static Mux.DependencyProperty SelectedBrushProperty { get; } = Register<Mux.Media.Brush?>("SelectedBrush", null);
    public static Mux.DependencyProperty SelectedBrushIndexProperty { get; } = Register("SelectedBrushIndex", 0);
    public static Mux.DependencyProperty SelectedStrokeWidthProperty { get; } = Register("SelectedStrokeWidth", 2.0);

    public IList<Mux.Media.Brush>? Palette { get => (IList<Mux.Media.Brush>?)GetValue(PaletteProperty); set => SetValue(PaletteProperty, value); }
    public double MinStrokeWidth { get => (double)GetValue(MinStrokeWidthProperty); set => SetValue(MinStrokeWidthProperty, value); }
    public double MaxStrokeWidth { get => (double)GetValue(MaxStrokeWidthProperty); set => SetValue(MaxStrokeWidthProperty, value); }
    public Mux.Media.Brush? SelectedBrush => (Mux.Media.Brush?)GetValue(SelectedBrushProperty);
    public int SelectedBrushIndex { get => (int)GetValue(SelectedBrushIndexProperty); set => SetValue(SelectedBrushIndexProperty, value); }
    public double SelectedStrokeWidth { get => (double)GetValue(SelectedStrokeWidthProperty); set => SetValue(SelectedStrokeWidthProperty, value); }
}

public class InkToolbarBallpointPenButton : InkToolbarPenButton
{
    public override InkToolbarTool ToolKind => InkToolbarTool.BallpointPen;
}

public class InkToolbarHighlighterButton : InkToolbarPenButton
{
    public override InkToolbarTool ToolKind => InkToolbarTool.Highlighter;
}

public class InkToolbarPencilButton : InkToolbarPenButton
{
    public override InkToolbarTool ToolKind => InkToolbarTool.Pencil;
}

public class InkToolbarEraserButton : InkToolbarToolButton
{
    public static Mux.DependencyProperty IsClearAllVisibleProperty { get; } =
        Mux.DependencyProperty.Register("IsClearAllVisible", typeof(bool), typeof(InkToolbarEraserButton), new Mux.PropertyMetadata(true));

    public override InkToolbarTool ToolKind => InkToolbarTool.Eraser;
    public bool IsClearAllVisible { get => (bool)GetValue(IsClearAllVisibleProperty); set => SetValue(IsClearAllVisibleProperty, value); }
}

public class InkToolbarCustomToolButton : InkToolbarToolButton
{
    public static Mux.DependencyProperty ConfigurationContentProperty { get; } =
        Mux.DependencyProperty.Register("ConfigurationContent", typeof(Mux.UIElement), typeof(InkToolbarCustomToolButton), new Mux.PropertyMetadata(null));

    public Mux.UIElement? ConfigurationContent { get => (Mux.UIElement?)GetValue(ConfigurationContentProperty); set => SetValue(ConfigurationContentProperty, value); }
}

/* a toggle of the toolbar (ruler, custom): a CheckBox, like Windows' */
public class InkToolbarToggleButton : CheckBox
{
    public InkToolbarToggleButton() => InkFixme.Once(this);

    public virtual InkToolbarToggle ToggleKind => InkToolbarToggle.Custom;
}

public class InkToolbarCustomToggleButton : InkToolbarToggleButton
{
}
