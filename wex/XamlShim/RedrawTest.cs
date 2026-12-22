// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* Self-test: what changes while a window has no size (minimized) is drawn when it has one again, and nothing recorded
 * without a size is ever presented (BXAML-69, the fork's CompositionTarget.Rendering.cs). A composition target of the
 * test's own records and draws the tree of a window that is never shown, step by step, into a bitmap. */
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media;
using Uno.UI.Composition.Drawing;
using MuxControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim;

static unsafe class RedrawTest
{
    const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    sealed class Bitmap(int width, int height) : ISoftwareRenderTarget
    {
        readonly nint pixels = (nint)NativeMemory.AllocZeroed((nuint)(width * height * 4));
        public nint Pixels => pixels;
        public int RowBytes => width * 4;
        public int Width => width;
        public int Height => height;
        public GraphicsColorFormat ColorFormat => GraphicsColorFormat.Bgra8888;
        public uint At(int x, int y) => ((uint*)pixels)[y * width + x] & 0xffffff;
        public void Dispose() { }
    }

    /* Uno's ISwapChain is internal to its drawing assembly: a proxy, which keeps its pixels as the Win32 one does */
    public class SwapChain : DispatchProxy
    {
        internal ISoftwareRenderTarget? Target;
        internal int Acquired;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case "AcquireRenderTarget":
                    Acquired++;
                    int w = (int)args![0]!, h = (int)args[1]!;
                    if (Target == null || Target.Width != w || Target.Height != h) Target = new Bitmap(w, h);
                    return Target;
                case "get_PreservesContents" or "get_IsReadyForFrame": return true;
                case "get_Kind": return GraphicsContextKind.Software;
                default: return null;
            }
        }
    }

    static SolidColorBrush Brush(byte r, byte g, byte b) => new(Windows.UI.Color.FromArgb(255, r, g, b));

    public static void Run(Action<bool, string> check)
    {
        var part = new MuxControls.Border
        {
            Width = 20, Height = 20, Background = Brush(0, 0, 255),
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Left, VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Top,
        };
        var content = new MuxControls.Grid { Background = Brush(255, 0, 0) };
        content.Children.Add(part);
        var window = new Microsoft.UI.Xaml.Window { Content = content };
        /* the content has no XamlRoot before the window is shown; the window has */
        var tree = window.WindowImplementation.XamlRoot?.VisualTree;
        var root = tree?.RootElement as Microsoft.UI.Xaml.FrameworkElement;
        if (root == null) { check(false, "redraw after minimize: the window has no root element"); return; }

        var target = new CompositionTarget(tree!.ContentRoot);
        var type = typeof(CompositionTarget);
        var render = type.GetMethod("Render", any, null, Type.EmptyTypes, null);
        var draw = type.GetMethod("Draw", any);
        var bounds = type.GetField("_xamlRootBounds", any);
        var scale = type.GetField("_xamlRootRasterizationScale", any);
        if (render == null || draw == null || bounds == null || scale == null)
        {
            check(false, "redraw after minimize: Uno's CompositionTarget.Render, Draw, _xamlRootBounds or _xamlRootRasterizationScale is missing");
            return;
        }
        var proxy = DispatchProxy.Create(draw.GetParameters()[0].ParameterType, typeof(SwapChain));
        var chain = (SwapChain)proxy;

        void Record(double w, double h) { root.Width = w; root.Height = h; render.Invoke(target, null); }
        void Draw(double w, double h)
        {
            bounds.SetValue(target, new Windows.Foundation.Size(w, h));
            scale.SetValue(target, 1f);
            draw.Invoke(target, [proxy, null, null]);
        }
        string Seen() => chain.Target is Bitmap b ? $"{b.At(5, 5):x6} and {b.At(50, 50):x6}" : "nothing";

        root.Width = 100;
        root.Height = 80;
        root.Measure(new Windows.Foundation.Size(100, 80));
        root.Arrange(new Windows.Foundation.Rect(0, 0, 100, 80));
        Record(100, 80);
        Draw(100, 80);
        check(Seen() == "0000ff and ff0000", $"redraw after minimize: the first frame is drawn: {Seen()}");

        /* minimized: a change, a frame without a size */
        part.Background = Brush(0, 255, 0);
        Record(0, 0);
        var before = chain.Acquired;
        Draw(0, 0);
        /* restored, and the render thread comes before the first new frame */
        Draw(100, 80);
        check(chain.Acquired == before && Seen() == "0000ff and ff0000", $"redraw after minimize: a frame recorded without a size is not presented: {chain.Acquired - before} presented, {Seen()}");

        Record(100, 80);
        Draw(100, 80);
        check(Seen() == "00ff00 and ff0000", $"redraw after minimize: the change made meanwhile is drawn: {Seen()}");

        /* and a later change alone still repaints only its part */
        ((Bitmap)chain.Target!).Mark(50, 50, 0x123456);
        part.Background = Brush(0, 0, 255);
        Record(100, 80);
        Draw(100, 80);
        check(Seen() == "0000ff and 123456", $"redraw after minimize: the next change repaints only its part: {Seen()}");
        window.Close();
    }

    static void Mark(this Bitmap b, int x, int y, uint colour) => ((uint*)b.Pixels)[y * b.Width + x] = colour | 0xff000000;
}
