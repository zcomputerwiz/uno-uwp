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
            PanelSwapChain();
            TextDocumentObjects();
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

    /* what the Calculator's equation box does on Enter: the selection, a range from it, the range's format, the MathML */
    static void TextDocumentObjects()
    {
        var box = new Mux.Controls.RichEditBox();
        var host = new Mux.Controls.Grid();
        host.Children.Add(box);
        var abi = Ccw.Get(Shim.For(box.TextDocument));
        int hr = Ccw.QueryInterface(abi, Iids.UI_Text_ITextDocument, out var document);
        Ccw.ComRelease(abi);
        Check(hr == 0, $"a text document answers for ITextDocument: {hr:x8}");
        if (hr < 0) return;
        var text = HString.Create("abcd");
        hr = UI_Text_ITextDocument_Call.SetText(document, 0, text);
        Check(hr == 0, $"its SetText: {hr:x8}");
        IntPtr selection, range = IntPtr.Zero, format = IntPtr.Zero, paragraph = IntPtr.Zero;
        hr = UI_Text_ITextDocument_Call.get_Selection(document, &selection);
        Check(hr == 0 && Ccw.QueryInterface(selection, Iids.UI_Text_ITextSelection, out var asSelection) == 0 && asSelection == selection,
              $"the selection is an ITextSelection: {hr:x8}");
        hr = Ccw.QueryInterface(selection, Iids.UI_Text_ITextRange, out var asRange);
        Check(hr == 0, $"and an ITextRange: {hr:x8}");
        if (hr < 0) return;
        int end = -1;
        hr = UI_Text_ITextRange_Call.SetRange(asRange, 1, 3);
        if (hr == 0) hr = UI_Text_ITextRange_Call.get_EndPosition(asRange, &end);
        Check(hr == 0 && end == 3, $"SetRange moves it: {hr:x8}, {end}");
        hr = UI_Text_ITextDocument_Call.GetRange(document, 0, end, &range);
        Check(hr == 0 && Ccw.QueryInterface(range, Iids.UI_Text_ITextRange, out _) == 0, $"GetRange gives an ITextRange: {hr:x8}");
        if (hr < 0) return;
        hr = UI_Text_ITextRange_Call.get_CharacterFormat(range, &format);
        Check(hr == 0 && Ccw.QueryInterface(format, Iids.UI_Text_ITextCharacterFormat, out _) == 0, $"its character format: {hr:x8}");
        if (hr == 0)
        {
            hr = UI_Text_ITextCharacterFormat_Call.put_Underline(format, 1 /* none */);
            Check(hr == 0, $"put_Underline: {hr:x8}");
        }
        hr = UI_Text_ITextRange_Call.get_ParagraphFormat(range, &paragraph);
        Check(hr == 0 && Ccw.QueryInterface(paragraph, Iids.UI_Text_ITextParagraphFormat, out _) == 0, $"its paragraph format: {hr:x8}");
    }

    [System.Runtime.InteropServices.DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(Guid* iid, IntPtr* factory);

    /* ISwapChainPanelNative::SetSwapChain through the native vtable: the frame presented last is the one the panel reads */
    static void PanelSwapChain()
    {
        var panel = new Mux.Controls.SwapChainPanel();
        var shim = (UI_Xaml_Controls_SwapChainPanel)Shim.For(panel);
        var abi = Ccw.Get(shim);
        int hr = Ccw.QueryInterface(abi, new Guid("f92f19d2-3ade-45a6-a20c-f6f1ea90554b"), out var native);
        Ccw.ComRelease(abi);
        Check(hr == 0, $"a SwapChainPanel answers for ISwapChainPanelNative: {hr:x8}");
        if (hr < 0) return;
        IntPtr device, context, factory, chain;
        hr = D3D11CreateDevice(IntPtr.Zero, 5 /* WARP */, IntPtr.Zero, 0x20 /* BGRA */, null, 0, 7, &device, null, &context);
        Check(hr == 0, $"a WARP device for the panel: {hr:x8}");
        if (hr < 0) return;
        var iid = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");   /* IDXGIFactory2 */
        hr = CreateDXGIFactory1(&iid, &factory);
        Check(hr == 0, $"a DXGI factory: {hr:x8}");
        if (hr < 0) return;
        /* DXGI_SWAP_CHAIN_DESC1: 64x32 B8G8R8A8, render target, 2 buffers, flip sequential, premultiplied */
        uint* desc = stackalloc uint[12] { 64, 32, 87, 0, 1, 0, 0x20, 2, 0, 3, 1, 0 };
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, IntPtr, IntPtr*, int>)(*(IntPtr**)factory)[24])(
            factory, device, desc, IntPtr.Zero, &chain);
        Check(hr == 0, $"a composition swap chain: {hr:x8}");
        if (hr < 0) return;
        var set = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)native)[3];
        hr = set(native, chain);
        Check(hr == 0, $"SetSwapChain: {hr:x8}");
        float* red = stackalloc float[4] { 1, 0, 0, 1 };
        float* blue = stackalloc float[4] { 0, 0, 1, 1 };
        Present(device, context, chain, red);
        Check(shim.Look() == 0xffff0000, $"the panel reads the first frame: {shim.Look():x8}");
        Present(device, context, chain, blue);
        Check(shim.Look() == 0xff0000ff, $"the panel reads the second frame: {shim.Look():x8}");
        Check(panel.Background is Mux.Media.ImageBrush { ImageSource: Mux.Media.Imaging.WriteableBitmap { PixelWidth: 64, PixelHeight: 32 } },
              "its background shows a bitmap of the swap chain's size");
        hr = set(native, IntPtr.Zero);
        Check(hr == 0 && panel.Background == null, $"SetSwapChain(NULL) takes the frame away: {hr:x8}");
        Ccw.ComRelease(chain);
        Ccw.ComRelease(factory);
        Ccw.ComRelease(context);
        Ccw.ComRelease(device);
        Ccw.ComRelease(native);
    }

    static void Present(IntPtr device, IntPtr context, IntPtr chain, float* colour)
    {
        IntPtr texture, view;
        var iid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)(*(IntPtr**)chain)[9])(chain, 0, &iid, &texture);
        if (hr < 0) throw new InvalidOperationException($"GetBuffer {hr:x8}");
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, IntPtr*, int>)(*(IntPtr**)device)[9])(device, texture, null, &view);
        Ccw.ComRelease(texture);
        if (hr < 0) throw new InvalidOperationException($"CreateRenderTargetView {hr:x8}");
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)(*(IntPtr**)context)[50])(context, view, colour);
        Ccw.ComRelease(view);
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)(*(IntPtr**)chain)[8])(chain, 0, 0);
        if (hr < 0) throw new InvalidOperationException($"Present {hr:x8}");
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
