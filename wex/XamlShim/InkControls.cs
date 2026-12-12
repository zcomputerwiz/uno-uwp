// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Stand-ins for the ink controls of Windows.UI.Xaml.Controls, which Uno does not have (BNPAD-29): an application's
// compiled XAML that names InkCanvas or InkToolbar loads, and its code's casts to the controls' interfaces succeed.
// InkCanvas inks through Wine's InkPresenter; the other controls' properties keep their values. The XAML reader finds
// them by their CLR names in a presentation namespace; the generated shim classes (classes.txt) serve them to the
// application. Each class logs a FIXME the first time one is made, so a log shows which ink controls an application
// reached.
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

/* a surface for ink. As on Windows, its pointer input is the ink's before the XAML tree's (independent input): a press
 * of the first button over the canvas (its area within its ancestors', no popup open over it) goes to Wine's
 * InkPresenter, and when the presenter takes it the stroke is the ink's until it ends, whatever elements lie above the
 * canvas; the island's window procedure hands it over (IndependentInput). The presenter inks the stroke (raising the
 * wet stroke and collected events) and keeps it in its container or, under custom drying, for the application to
 * draw. The canvas draws the wet stroke as a line in the stroke's colour and width; without custom drying the line
 * stays as the stroke (FIXME: a change of the container afterwards, Clear or a deletion, is not shown). */
public class InkCanvas : Grid
{
    /* the canvases on screen, for the island's window procedure */
    static readonly List<WeakReference<InkCanvas>> live = new();

    public InkCanvas()
    {
        InkFixme.Once(this);
        Loaded += (_, _) =>
        {
            lock (live)
            {
                live.RemoveAll(r => !r.TryGetTarget(out var c) || c == this);
                live.Add(new WeakReference<InkCanvas>(this));
            }
        };
        Unloaded += (_, _) =>
        {
            lock (live) live.RemoveAll(r => !r.TryGetTarget(out var c) || c == this);
            if (active == this) Cancel();
        };
    }

    [global::System.Runtime.InteropServices.DllImport("windows.ui.input.inking.dll")]
    static extern unsafe int WineInkCreatePresenter(IntPtr* presenter);

    [global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct WineInkInput
    {
        public float X, Y, Pressure;
        public ulong Timestamp;
        public uint Color;
        public float Width;
        public uint Flags;
    }

    [global::System.Runtime.InteropServices.DllImport("windows.ui.input.inking.dll")]
    static extern unsafe int WineInkPresenterInput(IntPtr presenter, uint kind, uint device, uint pointerId, WineInkInput* input);

    [global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct POINTER_INFO
    {
        public uint pointerType, pointerId, frameId, pointerFlags;
        public IntPtr sourceDevice, hwndTarget;
        public int pixelX, pixelY, himetricX, himetricY, rawPixelX, rawPixelY, rawHimetricX, rawHimetricY;
        public uint time, historyCount;
        public int inputData;
        public uint keyStates;
        public ulong performanceCount;
        public int buttonChangeType;
    }

    [global::System.Runtime.InteropServices.DllImport("user32.dll")] static extern unsafe int GetPointerInfo(uint id, POINTER_INFO* info);
    [global::System.Runtime.InteropServices.DllImport("user32.dll")] static extern unsafe int ScreenToClient(IntPtr hwnd, int* point);
    [global::System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr hwnd);
    [global::System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseCapture();

    const uint Inked = 1, CustomDry = 2, Highlighter = 4;
    const uint WM_POINTERUPDATE = 0x0245, WM_POINTERDOWN = 0x0246, WM_POINTERUP = 0x0247, WM_POINTERCAPTURECHANGED = 0x024C;
    const uint POINTER_FLAG_FIRSTBUTTON = 0x10;

    IntPtr presenter;
    Shapes.Polyline? wet;
    static bool inputMissing;
    /* the canvas inking a stroke, its pointer and the island window holding the capture */
    static InkCanvas? active;
    static uint activePointer;
    static IntPtr activeWindow;

    /* CoreInputDeviceTypes of a pointer type (PT_TOUCH 2, PT_PEN 3, PT_MOUSE 4): touch 1, pen 2, mouse 4 */
    static uint DeviceType(uint pointerType) => pointerType switch { 2 => 1u, 3 => 2u, _ => 4u };

    /* the island's window procedure: true when the message was the ink's (Uno does not see it) */
    internal static unsafe bool IndependentInput(IntPtr hwnd, uint msg, IntPtr wParam)
    {
        if (inputMissing || msg is not (WM_POINTERDOWN or WM_POINTERUPDATE or WM_POINTERUP or WM_POINTERCAPTURECHANGED)) return false;
        uint id = (uint)((long)wParam & 0xffff);
        if (msg == WM_POINTERCAPTURECHANGED)
        {
            if (active == null || id != activePointer) return false;
            Cancel();
            return true;
        }
        if (msg != WM_POINTERDOWN && (active == null || id != activePointer)) return false;
        POINTER_INFO info;
        if (GetPointerInfo(id, &info) == 0) return false;
        int* client = stackalloc int[2];
        client[0] = info.pixelX;
        client[1] = info.pixelY;
        _ = ScreenToClient(hwnd, client);
        if (msg == WM_POINTERDOWN)
        {
            if ((info.pointerFlags & POINTER_FLAG_FIRSTBUTTON) == 0) return false;
            if (active != null) Cancel();
            foreach (var canvas in Canvases())
            {
                if (canvas.XamlRoot is not { } root || root.Content is not Mux.UIElement content) continue;
                var scale = root.RasterizationScale > 0 ? root.RasterizationScale : 1;
                var at = new global::Windows.Foundation.Point(client[0] / scale, client[1] / scale);
                if (!canvas.Covers(content, at)) continue;
                if (canvas.Input(0, DeviceType(info.pointerType), id, content, at, info.time) is null) return false;
                active = canvas;
                activePointer = id;
                activeWindow = hwnd;
                SetCapture(hwnd);
                return true;
            }
            return false;
        }
        var canvasRoot = active!.XamlRoot;
        if (canvasRoot?.Content is not Mux.UIElement activeContent) { Cancel(); return true; }
        var s = canvasRoot.RasterizationScale > 0 ? canvasRoot.RasterizationScale : 1;
        var point = new global::Windows.Foundation.Point(client[0] / s, client[1] / s);
        var ending = active;
        if (msg == WM_POINTERUP) { active = null; _ = ReleaseCapture(); }
        ending.Input(msg == WM_POINTERUP ? 2u : 1u, DeviceType(info.pointerType), id, activeContent, point, info.time);
        return true;
    }

    static List<InkCanvas> Canvases()
    {
        var list = new List<InkCanvas>();
        lock (live)
        {
            live.RemoveAll(r => !r.TryGetTarget(out _));
            foreach (var r in live) if (r.TryGetTarget(out var c)) list.Add(c);
        }
        /* the last loaded first: it is drawn above the others */
        list.Reverse();
        return list;
    }

    /* the canvas is shown and the point is within it and within each of its ancestors, with no open popup there */
    bool Covers(Mux.UIElement content, global::Windows.Foundation.Point at)
    {
        if (presenter == IntPtr.Zero) return false;
        for (Mux.DependencyObject? o = this; o != null; o = Mux.Media.VisualTreeHelper.GetParent(o))
        {
            if (o is not Mux.UIElement e) continue;
            if (e.Visibility != Mux.Visibility.Visible) return false;
            if (e is Mux.FrameworkElement f)
            {
                var bounds = f.TransformToVisual(content).TransformBounds(new global::Windows.Foundation.Rect(0, 0, f.ActualWidth, f.ActualHeight));
                if (!bounds.Contains(at)) return false;
            }
            if (e == content) break;
        }
        foreach (var popup in Mux.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
            if (popup.Child is Mux.FrameworkElement child &&
                child.TransformToVisual(content).TransformBounds(new global::Windows.Foundation.Rect(0, 0, child.ActualWidth, child.ActualHeight)).Contains(at))
                return false;
        return true;
    }

    /* one point of the stroke to the presenter; the presenter's flags when it took it */
    unsafe uint? Input(uint kind, uint device, uint id, Mux.UIElement content, global::Windows.Foundation.Point at, uint time)
    {
        var position = content.TransformToVisual(this).TransformPoint(at);
        var input = new WineInkInput { X = (float)position.X, Y = (float)position.Y, Pressure = 0.5f, Timestamp = (ulong)time * 1000 };
        int hr;
        try { hr = WineInkPresenterInput(presenter, kind, device, id, &input); }
        catch (EntryPointNotFoundException)
        {
            XamlShim.Abi.Ccw.Log("FIXME: Wine's InkPresenter takes no input (no WineInkPresenterInput)");
            inputMissing = true;
            return null;
        }
        if (hr != 0 || (input.Flags & Inked) == 0)
        {
            if (kind != 0) EndWet(remove: true);
            return null;
        }
        switch (kind)
        {
        case 0:
            EndWet(remove: true);
            wet = new Shapes.Polyline
            {
                Stroke = new Mux.Media.SolidColorBrush(global::Windows.UI.Color.FromArgb((byte)(input.Color >> 24), (byte)(input.Color >> 16),
                                                                                          (byte)(input.Color >> 8), (byte)input.Color)),
                StrokeThickness = Math.Max(1, input.Width),
                StrokeLineJoin = Mux.Media.PenLineJoin.Round,
                StrokeStartLineCap = Mux.Media.PenLineCap.Round,
                StrokeEndLineCap = Mux.Media.PenLineCap.Round,
                Opacity = (input.Flags & Highlighter) != 0 ? 0.5 : 1,
                IsHitTestVisible = false,
            };
            wet.Points.Add(position);
            /* a dot for a press without a move */
            wet.Points.Add(position);
            Children.Add(wet);
            break;
        case 1:
            wet?.Points.Add(position);
            break;
        default:
            if (kind == 2) wet?.Points.Add(position);
            /* the application draws the collected strokes itself under custom drying */
            EndWet(remove: kind == 3 || (input.Flags & CustomDry) != 0);
            break;
        }
        return input.Flags;
    }

    /* the stroke ends without being collected: capture lost, or the canvas left the tree */
    static unsafe void Cancel()
    {
        var canvas = active;
        active = null;
        if (canvas == null) return;
        if (GetCaptureWindow() == activeWindow) _ = ReleaseCapture();
        var input = new WineInkInput();
        if (canvas.presenter != IntPtr.Zero) _ = WineInkPresenterInput(canvas.presenter, 3, 0, activePointer, &input);
        canvas.EndWet(remove: true);
    }

    [global::System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetCapture")] static extern IntPtr GetCaptureWindow();

    void EndWet(bool remove)
    {
        if (wet != null && remove) Children.Remove(wet);
        wet = null;
    }

    ~InkCanvas()
    {
        if (presenter != IntPtr.Zero) global::System.Runtime.InteropServices.Marshal.Release(presenter);
    }

    /* Windows.UI.Input.Inking.InkPresenter, the same one each time: Wine's, which the canvas's input goes to. A reference
     * to it is IntPtr.Zero if Wine has none. */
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
    /* Windows' pen buttons carry their configuration flyout as the attached flyout (applications look it up when a
     * pen is checked): here a slider for the stroke width */
    public InkToolbarPenButton()
    {
        var slider = new Slider { Width = 240, StepFrequency = 1 };
        slider.SetBinding(Primitives.RangeBase.MinimumProperty, new Mux.Data.Binding { Source = this, Path = new Mux.PropertyPath("MinStrokeWidth") });
        slider.SetBinding(Primitives.RangeBase.MaximumProperty, new Mux.Data.Binding { Source = this, Path = new Mux.PropertyPath("MaxStrokeWidth") });
        slider.SetBinding(Primitives.RangeBase.ValueProperty,
                          new Mux.Data.Binding { Source = this, Path = new Mux.PropertyPath("SelectedStrokeWidth"), Mode = Mux.Data.BindingMode.TwoWay });
        Primitives.FlyoutBase.SetAttachedFlyout(this, new Flyout { Content = slider });
    }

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

    /* Windows' eraser carries its flyout ("erase all ink") as the attached flyout */
    public InkToolbarEraserButton()
    {
        var clear = new InkToolbarFlyoutItem { Content = "Erase all ink" };
        clear.SetBinding(Mux.UIElement.VisibilityProperty, new Mux.Data.Binding
        {
            Source = this, Path = new Mux.PropertyPath("IsClearAllVisible"), Converter = new BoolToVisibility(),
        });
        Primitives.FlyoutBase.SetAttachedFlyout(this, new Flyout { Content = clear });
    }

    sealed class BoolToVisibility : Mux.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is true ? Mux.Visibility.Visible : Mux.Visibility.Collapsed;
        public object ConvertBack(object value, Type targetType, object parameter, string language) => value is Mux.Visibility.Visible;
    }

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

public enum InkToolbarFlyoutItemKind { Simple = 0, Radio = 1, Check = 2, RadioCheck = 3 }

/* an item of a tool's flyout (the eraser's "erase all"): a button that may be checked, like Windows' */
public class InkToolbarFlyoutItem : Primitives.ButtonBase
{
    public InkToolbarFlyoutItem() => InkFixme.Once(this);

    static Mux.DependencyProperty Register<T>(string name, T value) =>
        Mux.DependencyProperty.Register(name, typeof(T), typeof(InkToolbarFlyoutItem), new Mux.PropertyMetadata(value));

    public static Mux.DependencyProperty KindProperty { get; } = Register("Kind", InkToolbarFlyoutItemKind.Simple);
    public static Mux.DependencyProperty IsCheckedProperty { get; } = Register("IsChecked", false);

    public InkToolbarFlyoutItemKind Kind { get => (InkToolbarFlyoutItemKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public bool IsChecked { get => (bool)GetValue(IsCheckedProperty); set => SetValue(IsCheckedProperty, value); }

#pragma warning disable CS0067
    public event global::Windows.Foundation.TypedEventHandler<InkToolbarFlyoutItem, object?>? Checked;
    public event global::Windows.Foundation.TypedEventHandler<InkToolbarFlyoutItem, object?>? Unchecked;
#pragma warning restore CS0067
}
