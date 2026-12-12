// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// "XamlShim.exe --selftest FILE": checks of shim rules that need no application, through the native vtables an
// application calls. One line per check ("ok" or "FAIL"), then a summary; the exit code is the number of failures.

using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

static unsafe class SelfTest
{
    const int E_ACCESSDENIED = unchecked((int)0x80070005);
    static readonly List<string> lines = new();
    static int failures;

    static void Check(bool good, string what)
    {
        lines.Add((good ? "ok   " : "FAIL ") + what);
        if (!good) failures++;
    }

    public static int Run(string file)
    {
        try
        {
            /* Uno's objects need its host on this thread: the islands start, which leaves the thread to us */
            int started = Islands.EnsureStarted();
            Check(started == 0, $"the Uno host starts on this thread: {started:x8}");
            MutableSetterRule();
            CompositionNotActivatable();
            RoutedEventBoxing();
            LargeSurfaceBrush();
        }
        catch (Exception e)
        {
            Check(false, $"exception: {e}");
        }
        lines.Add($"{lines.Count - failures} ok, {failures} failed");
        File.WriteAllLines(file, lines);
        return failures;
    }

    static IntPtr SetterAbi(Mux.Setter setter, Guid iid)
    {
        var p = Ccw.Get(Shim.For(setter));
        int hr = Ccw.QueryInterface(p, iid, out var q);
        Ccw.ComRelease(p);
        if (hr < 0) throw new InvalidOperationException($"setter does not answer for {iid}");
        return q;
    }

    /* a Setter with x:ConnectionId keeps a writable Value after sealing, and the new value reaches the elements whose
     * style (or BasedOn style) holds it; other sealed setters, and Property and Target of every sealed setter, refuse */
    static void MutableSetterRule()
    {
        var mutable = new Mux.Setter(Mux.FrameworkElement.WidthProperty, 10.0);
        var fixedSetter = new Mux.Setter(Mux.FrameworkElement.HeightProperty, 20.0);
        var baseStyle = new Mux.Style(typeof(Mux.Controls.Border));
        baseStyle.Setters.Add(mutable);
        baseStyle.Setters.Add(fixedSetter);
        var direct = new Mux.Controls.Border { Style = baseStyle };
        var derived = new Mux.Controls.Border { Style = new Mux.Style(typeof(Mux.Controls.Border)) { BasedOn = baseStyle } };
        var other = new Mux.Controls.Border();
        var host = new Mux.Controls.Grid();
        host.Children.Add(direct);
        host.Children.Add(derived);
        host.Children.Add(other);
        derived.Style.Seal();
        Check(mutable.IsSealed && fixedSetter.IsSealed, "the setters are sealed with their style");
        Check(direct.Width == 10 && derived.Width == 10, "the style applies before the change");

        MutableSetters.Add(mutable, host);   /* what XbfLoader does for a connected setter */

        var setter = SetterAbi(mutable, Iids.UI_Xaml_ISetter);
        var value = Boxing.Box(30.0);
        int hr = UI_Xaml_ISetter_Call.put_Value(setter, value);
        Check(hr == 0, $"put_Value on a sealed mutable setter: {hr:x8}");
        Check(direct.Width == 30, $"the element using the style gets the new value ({direct.Width})");
        Check(derived.Width == 30, $"the element using a style based on it gets the new value ({derived.Width})");
        Check(double.IsNaN(other.Width), "an element without the style is untouched");
        hr = UI_Xaml_ISetter_Call.put_Property(setter, IntPtr.Zero);
        Check(hr == E_ACCESSDENIED && mutable.Property == Mux.FrameworkElement.WidthProperty,
              $"put_Property on a sealed mutable setter: {hr:x8}");
        var setter2 = SetterAbi(mutable, Iids.UI_Xaml_ISetter2);
        hr = UI_Xaml_ISetter2_Call.put_Target(setter2, IntPtr.Zero);
        Check(hr == E_ACCESSDENIED, $"put_Target on a sealed mutable setter: {hr:x8}");
        Ccw.ComRelease(setter2);
        Ccw.ComRelease(setter);

        var fixedAbi = SetterAbi(fixedSetter, Iids.UI_Xaml_ISetter);
        hr = UI_Xaml_ISetter_Call.put_Value(fixedAbi, value);
        Check(hr == E_ACCESSDENIED, $"put_Value on a sealed setter that is not mutable: {hr:x8}");
        Check(fixedSetter.Value is double v && v == 20 && direct.Height == 20, "its value is unchanged");
        Ccw.ComRelease(fixedAbi);
        Ccw.ComRelease(value);
    }

    /* UIElement.PointerPressedEvent and the like are handed out as Windows.UI.Xaml.RoutedEvent */
    static void RoutedEventBoxing()
    {
        IntPtr p = IntPtr.Zero;
        string error = "";
        try { p = Boxing.BoxAs(Mux.UIElement.PointerPressedEvent, Iids.UI_Xaml_IRoutedEvent); }
        catch (Exception e) { error = e.Message; }
        Check(p != IntPtr.Zero && Boxing.Unbox(p) == Mux.UIElement.PointerPressedEvent,
              $"UIElement.PointerPressedEvent boxes as IRoutedEvent and back {error}");
        if (p != IntPtr.Zero) Ccw.ComRelease(p);
    }

    /* an image brush over a SurfaceImageSource larger than its backing bitmap places the backing at the source's top
     * left (Snipping Tool's editor: a 2097152 square source) instead of stretching it over the whole source */
    static void LargeSurfaceBrush()
    {
        IntPtr sis, inner;
        var factory = (IUI_Xaml_Media_Imaging_ISurfaceImageSourceFactory_Abi)new UI_Xaml_Media_Imaging_SurfaceImageSource_Factory();
        int hr = factory.CreateInstanceWithDimensionsAndOpacity(8 * UI_Xaml_Media_Imaging_SurfaceImageSource.Backing,
                                                                2 * UI_Xaml_Media_Imaging_SurfaceImageSource.Backing, 0,
                                                                IntPtr.Zero, &inner, &sis);
        Check(hr == 0 && sis != IntPtr.Zero, $"a large SurfaceImageSource is created: {hr:x8}");
        if (sis == IntPtr.Zero) return;
        var brush = new Mux.Media.ImageBrush();
        var abi = Ccw.Get(Shim.For(brush));
        hr = Ccw.QueryInterface(abi, Iids.UI_Xaml_Media_IImageBrush, out var brushAbi);
        Ccw.ComRelease(abi);
        if (hr >= 0)
        {
            hr = UI_Xaml_Media_IImageBrush_Call.put_ImageSource(brushAbi, sis);
            Ccw.ComRelease(brushAbi);
        }
        var scale = brush.RelativeTransform as Mux.Media.ScaleTransform;
        Check(hr == 0 && scale != null && scale.ScaleX == 0.125 && scale.ScaleY == 0.5,
              $"its brush (Fill) is scaled to the backing: {hr:x8}, {scale?.ScaleX},{scale?.ScaleY}");
        LargeSurfaceDraws(sis);
        Ccw.ComRelease(sis);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [System.Runtime.InteropServices.DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* levels,
                                        uint count, uint sdkVersion, IntPtr* device, int* level, IntPtr* context);

    /* BeginDraw on a source larger than its backing (the source is 8 x 2 backings): a rect past the source is
     * E_INVALIDARG, one wholly outside the backing E_NOTIMPL (never drawn nowhere), one across the backing's edge
     * draws its inside part */
    static void LargeSurfaceDraws(IntPtr sis)
    {
        const int E_INVALIDARG = unchecked((int)0x80070057), E_NOTIMPL = unchecked((int)0x80004001);
        int b = UI_Xaml_Media_Imaging_SurfaceImageSource.Backing;
        IntPtr device, native;
        int hr = D3D11CreateDevice(IntPtr.Zero, 5 /* WARP */, IntPtr.Zero, 0x20 /* BGRA */, null, 0, 7, &device, null, null);
        Check(hr == 0, $"a WARP device for the draws: {hr:x8}");
        if (hr < 0) return;
        hr = Ccw.QueryInterface(sis, new Guid("f2e9edc1-d307-4525-9886-0fafaa44163c"), out native);
        var v = *(IntPtr**)native;
        hr = hr < 0 ? hr : ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)v[3])(native, device);
        Check(hr == 0, $"SetDevice: {hr:x8}");
        bool got;
        hr = Draw(native, 8 * b - 16, 0, 8 * b + 16, 16, false, out got);
        Check(hr == E_INVALIDARG && !got, $"BeginDraw past the source: {hr:x8}");
        hr = Draw(native, b, 0, b + 16, 16, false, out got);
        Check(hr == E_NOTIMPL && !got, $"BeginDraw inside the source, outside the backing: {hr:x8}");
        hr = Draw(native, 0, b + 16, 16, b + 32, false, out got);
        Check(hr == E_NOTIMPL && !got, $"BeginDraw below the backing: {hr:x8}");
        hr = Draw(native, b - 16, 0, b + 16, 16, true, out got);
        Check(hr == 0 && got, $"BeginDraw and EndDraw across the backing's edge: {hr:x8}");
        hr = Draw(native, 0, 0, 16, 16, true, out got);
        Check(hr == 0 && got, $"BeginDraw and EndDraw inside the backing afterwards: {hr:x8}");
        Ccw.ComRelease(native);
        Ccw.ComRelease(device);
    }

    /* ISurfaceImageSourceNative::BeginDraw on rect, then EndDraw when finish; got: a surface was handed out */
    static int Draw(IntPtr native, int l, int t, int r, int bottom, bool finish, out bool got)
    {
        var v = *(IntPtr**)native;
        IntPtr surface = IntPtr.Zero;
        POINT offset;
        int result = ((delegate* unmanaged[Stdcall]<IntPtr, RECT, IntPtr*, POINT*, int>)v[4])(
            native, new RECT { Left = l, Top = t, Right = r, Bottom = bottom }, &surface, &offset);
        got = surface != IntPtr.Zero;
        if (result == 0)
        {
            Ccw.ComRelease(surface);
            if (finish) result = ((delegate* unmanaged[Stdcall]<IntPtr, int>)v[5])(native);
        }
        return result;
    }

    /* the shim's Windows.UI.Composition wrappers are reached only through ElementCompositionPreview */
    static void CompositionNotActivatable()
    {
        foreach (var name in new[] { "Windows.UI.Composition.Compositor", "Windows.UI.Composition.Visual" })
        {
            IntPtr factory;
            int hr;
            fixed (char* n = name)
                hr = ((delegate* unmanaged<char*, IntPtr*, int>)&XamlShim.Activation.GetActivationFactory)(n, &factory);
            Check(hr < 0 && factory == IntPtr.Zero, $"{name} is not activatable from the shim: {hr:x8}");
        }
    }
}
