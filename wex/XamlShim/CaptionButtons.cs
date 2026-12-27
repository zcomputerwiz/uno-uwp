// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// A view extended into the title bar (CoreApplicationViewTitleBar.ExtendViewIntoTitleBar). Wine's twinapi.appcore takes
// the frame off the CoreWindow once a XAML host says it draws the caption buttons; this is that host. The two talk with
// the registered message WineCoreTitleBar, sent to the CoreWindow (enum title_bar_message in Wine's title_bar.c).
// The buttons and the window's thin border are elements above everything else in Uno's root, so that the application's
// content shows through them (ApplicationViewTitleBar.ButtonBackgroundColor is usually transparent).
// Sizes and behaviour measured on Windows 10 19045 (tests/uwp/xaml/cx-probe of WineExplorer, title bar session).
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;
using MuxControls = Microsoft.UI.Xaml.Controls;
using MuxMedia = Microsoft.UI.Xaml.Media;
using MuxShapes = Microsoft.UI.Xaml.Shapes;
using Color = Windows.UI.Color;

namespace XamlShim.Abi;

public static unsafe class TitleBarHost
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int ScreenToClient(IntPtr hwnd, int* point);
    [DllImport("user32.dll")] static extern int IsZoomed(IntPtr hwnd);

    public static readonly uint Message = RegisterWindowMessageW("WineCoreTitleBar");
    const int QueryHost = 1, Hosted = 2, Extended = 3, Show = 5, SetColor = 0x100, NoColor = 0x200;

    const double StripHeight = 32, ButtonWidth = 46, RightInset = 188;
    const int WM_SYSCOMMAND = 0x0112, SC_MINIMIZE = 0xF020, SC_MAXIMIZE = 0xF030, SC_CLOSE = 0xF060, SC_RESTORE = 0xF120;
    const int HTTRANSPARENT = -1, HTCLIENT = 1, HTCAPTION = 2, HTLEFT = 10, HTBOTTOMRIGHT = 17;

    /* Wine's enum title_bar_color */
    enum Part
    {
        Foreground, Background, ButtonForeground, ButtonBackground, ButtonHoverForeground, ButtonHoverBackground,
        ButtonPressedForeground, ButtonPressedBackground, InactiveForeground, InactiveBackground,
        ButtonInactiveForeground, ButtonInactiveBackground, Count
    }

    static readonly Color?[] colors = new Color?[(int)Part.Count];
    static bool extended, active = true, shown = true;
    static MuxControls.Grid? overlay;
    static MuxControls.Border? border;
    static readonly List<CaptionButton> buttons = new();

    /* Window.SetTitleBar: the part of the strip that moves the window; null: all of it */
    public static Mux.UIElement? Element;

    /* the CoreWindow has its XAML window: this process draws the caption buttons from now on */
    public static void Announce()
    {
        var taken = SendMessageW(FrameworkView.CoreHwnd, Message, Hosted, IntPtr.Zero);
        Ccw.Log($"title bar host announced: {(taken != IntPtr.Zero ? "the view asks for its title bar" : "no title bar object yet")}");
    }

    /* a message from Wine's title bar; false when it is not one for the host */
    public static bool Handle(IntPtr w, IntPtr l, out IntPtr result)
    {
        result = IntPtr.Zero;
        int code = (int)w;
        switch (code)
        {
            case QueryHost: result = 1; return true;
            case Extended:
                extended = l != IntPtr.Zero;
                Ccw.Log($"view extended into the title bar: {extended}");
                TellNavigation();
                Refresh();
                return true;
            case Show:   /* not in full screen mode */
                shown = l != IntPtr.Zero;
                Ccw.Log($"caption buttons shown: {shown}");
                TellNavigation();
                Update();
                return true;
            case >= SetColor and < SetColor + (int)Part.Count:
                uint argb = unchecked((uint)(long)l);
                colors[code - SetColor] = Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
                Update();
                return true;
            case >= NoColor and < NoColor + (int)Part.Count:
                colors[code - NoColor] = null;
                Update();
                return true;
        }
        return false;
    }

    /* NavigationView puts its menu button below the title bar the view is extended into */
    static void TellNavigation() => MuxControls.HostTitleBar.Set(extended ? StripHeight : 0, extended && shown);

    public static void SetActive(bool value) { active = value; Update(); }
    public static void SizeChanged() => Refresh();

    static MuxControls.Panel? Root()
    {
        Mux.DependencyObject? p = Mux.Window.Current?.Content;
        for (; p != null; p = MuxMedia.VisualTreeHelper.GetParent(p))
            if (p is MuxControls.Panel panel && p.GetType().Name is ("RootVisual" or "XamlIslandRoot")) return panel;
        return null;
    }

    /* Uno enters the children of an island's root into the live tree itself (VisualTree.AddRoot) and never marks the root
     * as live, so a child added by others is drawn but neither loaded nor hit-tested. The root counts as live while the
     * overlay is added or removed */
    static void AsLive(Mux.UIElement root, Action change)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var live = typeof(Mux.UIElement).GetProperty("IsActiveInVisualTree", any);
        var depth = typeof(Mux.UIElement).GetProperty("Depth", any);
        if (live?.SetMethod == null || depth?.SetMethod == null || live.GetValue(root) is true)
        {
            if (live?.SetMethod == null || depth?.SetMethod == null) Ccw.Log("caption buttons: Uno's live tree state is not reachable");
            change();
            return;
        }
        var oldDepth = depth.GetValue(root);
        live.SetValue(root, true);
        depth.SetValue(root, -1);
        try { change(); }
        finally { live.SetValue(root, false); depth.SetValue(root, oldDepth); }
    }

    static Mux.FrameworkElement? awaited;

    static void ContentLoaded(object sender, Mux.RoutedEventArgs e)
    {
        ((Mux.FrameworkElement)sender).Loaded -= ContentLoaded;
        if (awaited == sender) awaited = null;
        Refresh();
    }

    /* puts the overlay on Uno's root, or takes it off; called again when the window gets content */
    public static void Refresh()
    {
        if (!extended)
        {
            if (overlay != null && MuxMedia.VisualTreeHelper.GetParent(overlay) is MuxControls.Panel parent) AsLive(parent, () => parent.Children.Remove(overlay));
            return;
        }
        if (Root() is not { } root)
        {
            /* content gets its place below the root when it is loaded */
            if (Mux.Window.Current?.Content is Mux.FrameworkElement { IsLoaded: false } content && content != awaited)
            {
                awaited = content;
                content.Loaded += ContentLoaded;
            }
            return;
        }
        if (overlay == null)
        {
            overlay = Build();
            overlay.LayoutUpdated += (_, _) => Order();
        }
        if (!root.Children.Contains(overlay))
        {
            AsLive(root, () => root.Children.Add(overlay));
            Ccw.Log($"caption buttons placed, {root.Children.Count} children of the root");
        }
        if (Ccw.Tracing) Ccw.Log($"caption buttons: overlay {overlay.ActualWidth}x{overlay.ActualHeight} at z {MuxControls.Canvas.GetZIndex(overlay)}, loaded {overlay.IsLoaded}; " +
            string.Join(", ", root.Children.Select(c => $"{c.GetType().Name} z {MuxControls.Canvas.GetZIndex(c)} {(c as Mux.FrameworkElement)?.ActualWidth}x{(c as Mux.FrameworkElement)?.ActualHeight}")));
        Update();
    }

    /* A tooltip is a window of its own on Windows, above the caption buttons; every other popup is drawn below them. Uno
     * has all popups on one panel, so the buttons go below that panel while a tooltip is open. Opening and closing one
     * lays the panel out again */
    static void Order()
    {
        if (overlay?.XamlRoot is not { } root || MuxMedia.VisualTreeHelper.GetParent(overlay) is not MuxControls.Panel parent) return;
        var z = int.MaxValue;
        if (TooltipOpen(MuxMedia.VisualTreeHelper.GetOpenPopupsForXamlRoot(root)) &&
            parent.Children.FirstOrDefault(c => c.GetType().Name == "PopupRoot") is { } popups) z = MuxControls.Canvas.GetZIndex(popups) - 1;
        if (MuxControls.Canvas.GetZIndex(overlay) == z) return;
        MuxControls.Canvas.SetZIndex(overlay, z);
        if (Ccw.Tracing) Ccw.Log($"caption buttons at z {z}");
    }

    internal static bool TooltipOpen(IEnumerable<MuxControls.Primitives.Popup> popups) => popups.Any(p => p.Child is MuxControls.ToolTip);

    internal static MuxControls.Grid Build()
    {
        var grid = new MuxControls.Grid();
        MuxControls.Canvas.SetZIndex(grid, int.MaxValue);
        border = new MuxControls.Border
        {
            BorderThickness = new Mux.Thickness(1),
            BorderBrush = new MuxMedia.SolidColorBrush(Color.FromArgb(0x80, 0x60, 0x60, 0x60)),
            IsHitTestVisible = false,
        };
        var strip = new MuxControls.StackPanel
        {
            Orientation = MuxControls.Orientation.Horizontal,
            HorizontalAlignment = Mux.HorizontalAlignment.Right,
            VerticalAlignment = Mux.VerticalAlignment.Top,
            Height = StripHeight,
        };
        buttons.Clear();
        foreach (var kind in new[] { SC_MINIMIZE, SC_MAXIMIZE, SC_CLOSE })
        {
            var b = new CaptionButton(kind);
            buttons.Add(b);
            strip.Children.Add(b.Element);
        }
        grid.Children.Add(strip);
        grid.Children.Add(border);
        return grid;
    }

    static bool Zoomed => FrameworkView.CoreHwnd != IntPtr.Zero && IsZoomed(FrameworkView.CoreHwnd) != 0;

    static void Update()
    {
        if (overlay == null) return;
        overlay.Visibility = shown ? Mux.Visibility.Visible : Mux.Visibility.Collapsed;
        var zoomed = Zoomed;
        if (border != null) border.Visibility = zoomed ? Mux.Visibility.Collapsed : Mux.Visibility.Visible;
        foreach (var b in buttons) b.Update(zoomed);
    }

    /* WM_NCHITTEST of Uno's window, which covers the CoreWindow: the edges and the parts of the strip that move the
     * window go to the CoreWindow. Null: Uno's window answers as usual */
    public static IntPtr? HitTest(IntPtr child, IntPtr l)
    {
        if (!extended) return null;
        int hit = (int)SendMessageW(FrameworkView.CoreHwnd, 0x0084, IntPtr.Zero, l);
        if (hit is >= HTLEFT and <= HTBOTTOMRIGHT) return HTTRANSPARENT;
        if (hit != HTCAPTION) return HTCLIENT;
        int* p = stackalloc int[2] { (short)((long)l & 0xffff), (short)(((long)l >> 16) & 0xffff) };
        _ = ScreenToClient(child, p);
        var content = Mux.Window.Current?.Content;
        if (content?.XamlRoot is not { } root) return HTCLIENT;
        var scale = root.RasterizationScale > 0 ? root.RasterizationScale : 1;
        var at = new Windows.Foundation.Point(p[0] / scale, p[1] / scale);
        return InDragArea(at.X, root.Size.Width, () => Element is not { } e || OnTitleBar(root.VisualTree.RootElement, e, at)) ? HTTRANSPARENT : HTCLIENT;
    }

    /* Whether a press belongs to the title bar element: the ordinary hit test finds it or something in it. So what lies over it
     * (a button, a border, a text) gets its own presses, what lies under it none, and an element without a fill moves nothing.
     * Measured on Windows 10 (WineExplorer tests/uwp/xaml/cx-probe/LayersProbe.cpp). */
    internal static bool OnTitleBar(Mux.UIElement? root, Mux.UIElement element, Windows.Foundation.Point at)
    {
        for (Mux.DependencyObject? hit = Mux.Media.VisualTreeHelper.HitTest(at, root).element; hit != null; hit = Mux.Media.VisualTreeHelper.GetParent(hit))
            if (ReferenceEquals(hit, element)) return true;
        return false;
    }

    /* x inside the strip: never the buttons; the gap beside them always; else what titleBar says */
    internal static bool InDragArea(double x, double width, Func<bool> titleBar) =>
        x < width - 3 * ButtonWidth && (x >= width - RightInset || titleBar());

    static bool LightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int v || v != 0;
        }
        catch (Exception) { return true; }
    }

    /* foreground and background of a button; the close button keeps its red whatever the application sets */
    internal static (Color fore, Color back) Colors(bool close, bool over, bool pressed, bool isActive, bool light)
    {
        Color Of(Part part, Color otherwise) => colors[(int)part] ?? otherwise;
        var text = light ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, 255, 255, 255);
        var plain = light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0, 0, 0);
        if (close && pressed) return (Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 0xF1, 0x70, 0x7A));
        if (close && over) return (Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 0xE8, 0x11, 0x23));
        if (pressed) return (Of(Part.ButtonPressedForeground, text), Of(Part.ButtonPressedBackground, Color.FromArgb(0x33, text.R, text.G, text.B)));
        if (over) return (Of(Part.ButtonHoverForeground, text), Of(Part.ButtonHoverBackground, Color.FromArgb(0x1A, text.R, text.G, text.B)));
        if (!isActive) return (Of(Part.ButtonInactiveForeground, Color.FromArgb(255, 0x99, 0x99, 0x99)), Of(Part.ButtonInactiveBackground, plain));
        return (Of(Part.ButtonForeground, text), Of(Part.ButtonBackground, plain));
    }

    sealed class CaptionButton
    {
        public readonly MuxControls.Border Element;
        readonly int command;
        readonly MuxShapes.Path glyph;
        bool over, pressed, zoomed;
        int drawn = -1;

        public CaptionButton(int command)
        {
            this.command = command;
            glyph = new MuxShapes.Path
            {
                Width = 11, Height = 11, StrokeThickness = 1,
                HorizontalAlignment = Mux.HorizontalAlignment.Center,
                VerticalAlignment = Mux.VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            Element = new MuxControls.Border { Width = ButtonWidth, Height = StripHeight, Child = glyph };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Element,
                command == SC_MINIMIZE ? "Minimize" : command == SC_MAXIMIZE ? "Maximize" : "Close");
            Element.PointerEntered += (_, _) =>
            {
                over = true;
                Paint();
                if (Ccw.Tracing) Ccw.Log($"caption button {command:x}: the pointer is over it");
            };
            Element.PointerExited += (_, _) => { over = false; Paint(); };
            Element.PointerCaptureLost += (_, _) => { pressed = false; Paint(); };
            Element.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                if (!e.GetCurrentPoint(Element).Properties.IsLeftButtonPressed) return;
                pressed = Element.CapturePointer(e.Pointer);
                Paint();
            };
            Element.PointerReleased += (_, e) =>
            {
                e.Handled = true;
                var at = e.GetCurrentPoint(Element).Position;
                var click = pressed && at.X >= 0 && at.Y >= 0 && at.X < ButtonWidth && at.Y < StripHeight;
                pressed = false;
                Element.ReleasePointerCapture(e.Pointer);
                Paint();
                if (!click) return;
                over = false;
                var what = command == SC_MAXIMIZE && Zoomed ? SC_RESTORE : command;
                Ccw.Log($"caption button {what:x}");
                _ = PostMessageW(FrameworkView.CoreHwnd, WM_SYSCOMMAND, what, IntPtr.Zero);
            };
            Update(false);
        }

        public void Update(bool isZoomed)
        {
            zoomed = isZoomed;
            Paint();
        }

        void Paint()
        {
            var (fore, back) = Colors(command == SC_CLOSE, over && !pressed, pressed, active, LightTheme());
            Element.Background = new MuxMedia.SolidColorBrush(back);
            glyph.Stroke = new MuxMedia.SolidColorBrush(fore);
            var shape = command == SC_MAXIMIZE && zoomed ? SC_RESTORE : command;
            if (shape == drawn) return;
            drawn = shape;
            glyph.Data = Figures(shape);
        }

        /* 10x10 line drawings on pixel centres */
        static MuxMedia.Geometry Figures(int shape)
        {
            var g = new MuxMedia.PathGeometry();
            void Line(bool closed, params (double x, double y)[] points)
            {
                var f = new MuxMedia.PathFigure { StartPoint = new(points[0].x, points[0].y), IsClosed = closed, IsFilled = false };
                foreach (var (x, y) in points.Skip(1)) f.Segments.Add(new MuxMedia.LineSegment { Point = new(x, y) });
                g.Figures.Add(f);
            }
            switch (shape)
            {
                case SC_MINIMIZE: Line(false, (0, 5.5), (10, 5.5)); break;
                case SC_MAXIMIZE: Line(true, (0.5, 0.5), (9.5, 0.5), (9.5, 9.5), (0.5, 9.5)); break;
                case SC_RESTORE:
                    Line(true, (0.5, 2.5), (7.5, 2.5), (7.5, 9.5), (0.5, 9.5));
                    Line(false, (2.5, 2.5), (2.5, 0.5), (9.5, 0.5), (9.5, 7.5), (7.5, 7.5));
                    break;
                default: Line(false, (0, 0), (10, 10)); Line(false, (10, 0), (0, 10)); break;
            }
            return g;
        }
    }
}
