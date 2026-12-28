// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// "XamlShim.exe --selftest FILE": checks of shim rules that need no application, through the native vtables an
// application calls. One line per check ("ok" or "FAIL"), then a summary; the exit code is the number of failures.

using Muc = Microsoft.UI.Composition;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

static unsafe class SelfTest
{
    const int E_ACCESSDENIED = unchecked((int)0x80070005);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int PeekMessageW(void* msg, IntPtr hwnd, uint first, uint last, uint remove);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr DispatchMessageW(void* msg);
    static readonly List<string> lines = new();
    static int failures;

    /* Uno's Frame with pages whose types exist only in memory, as the stand-ins of an application's pages do */
    static void Navigation()
    {
        PageNavigation.Start();
        var first = NativeControls.TestPage("WexTest.FirstPage");
        var second = NativeControls.TestPage("WexTest.SecondPage");
        var frame = new Mux.Controls.Frame();
        var told = new List<string>();
        frame.Navigated += (_, e) => told.Add($"{e.NavigationMode} {e.SourcePageType?.Name} {e.Parameter}");
        var one = frame.Navigate(first, "a");
        var two = frame.Navigate(second, "b", new Mux.Media.Animation.EntranceNavigationTransitionInfo());
        var back = frame.CanGoBack;
        frame.GoBack();
        Check(one && two && back && frame.Content?.GetType() == first && frame.CurrentSourcePageType == first && frame.BackStackDepth == 0 && frame.CanGoForward &&
              told.SequenceEqual(["New FirstPage a", "New SecondPage b", "Back FirstPage a"]),
              $"navigation to pages made in memory, and back: {frame.Content?.GetType().Name}, {string.Join(", ", told)}");

        /* the history as the application gets it: IVector<PageStackEntry> */
        frame.Navigate(second);
        IntPtr native = Ccw.Get(Shim.For(frame), Iids.UI_Xaml_Controls_IFrame2), stack = IntPtr.Zero, entry = IntPtr.Zero;
        int got = UI_Xaml_Controls_IFrame2_Call.get_BackStack(native, &stack);
        uint size = 0;
        int counted = -1, read = -1;
        var vector = PInterface.Iid("pinterface({913337e9-11a1-4345-a3a2-4e7f956e222d};rc(Windows.UI.Xaml.Navigation.PageStackEntry;" +
                                    PInterface.Sig(Iids.UI_Xaml_Navigation_IPageStackEntry) + "))");
        if (got >= 0 && Ccw.QueryInterface(stack, vector, out var list) >= 0)
        {
            counted = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)list)[7])(list, &size);
            read = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)list)[6])(list, 0, &entry);
            Ccw.ComRelease(list);
        }
        Check(counted == 0 && size == 1 && read == 0 && Shim.UnoOf(entry) is Mux.Navigation.PageStackEntry { SourcePageType: var page } && page == first,
              $"the back stack as a vector: {got:x8} {counted:x8} {size} entries, {read:x8}");
        if (entry != IntPtr.Zero) Ccw.ComRelease(entry);
        if (stack != IntPtr.Zero) Ccw.ComRelease(stack);
        Ccw.ComRelease(native);
    }

    /* a layout over the stand-in's base without an application behind it: Uno's own behaviour, no endless call */
    static void Layouts()
    {
        var layout = new VirtualizingLayoutStandIn();
        IntPtr p = Ccw.Get(Shim.For(layout), Iids.Microsoft_UI_Xaml_Controls_IVirtualizingLayoutOverrides);
        var repeater = new Mux.Controls.ItemsRepeater { ItemsSource = new[] { "a" }, Layout = layout };
        string measured;
        try { repeater.Measure(new global::Windows.Foundation.Size(100, 100)); measured = "measured"; }
        catch (NotImplementedException) { measured = "NotImplementedException"; }
        Check(p != IntPtr.Zero && measured == "NotImplementedException", $"a layout without a measure: overrides {(p != IntPtr.Zero ? "there" : "missing")}, {measured}");
        if (p != IntPtr.Zero) Ccw.ComRelease(p);
    }

    /* the lists of a ShapeVisual and of a gradient brush: IVector under the interface ids an application asks for */
    static unsafe void CompositionLists()
    {
        var c = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        void Fill(object list, object item, Guid itemIid, string iid, Func<int> count)
        {
            IntPtr p = Ccw.Get(Shim.For(list)), native = Ccw.Get(Shim.For(item), itemIid), again = IntPtr.Zero;
            uint size = 0;
            int hr = Ccw.QueryInterface(p, new Guid(iid), out var vector);
            if (hr >= 0)
            {
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)vector)[13])(vector, native);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)vector)[7])(vector, &size);
                if (hr >= 0) ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)vector)[6])(vector, 0, &again);
                Ccw.ComRelease(vector);
            }
            Check(hr == 0 && size == 1 && count() == 1 && again == native, $"{list.GetType().Name} as a vector: {hr:x8}, {size} item, Uno has {count()}, the same back {again == native}");
            if (again != IntPtr.Zero) Ccw.ComRelease(again);
            Ccw.ComRelease(native);
            Ccw.ComRelease(p);
        }
        var shapes = c.CreateShapeVisual().Shapes;
        Fill(shapes, c.CreateSpriteShape(), Iids.UI_Composition_ICompositionShape, "42d4219a-be1b-5091-8f1e-90270840fc2d", () => shapes.Count);
        var stops = c.CreateLinearGradientBrush().ColorStops;
        Fill(stops, c.CreateColorGradientStop(), Iids.UI_Composition_ICompositionColorGradientStop, "bf2e107e-f3db-56cd-91ed-c1129406d552", () => stops.Count);
    }

    /* the composition classes Uno has not: a shadow keeps its values, a group starts its animations on the object */
    static unsafe void OwnComposition()
    {
        CompositionLists();
        var c = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        IntPtr compositor = Ccw.Get(Shim.For(c), Iids.UI_Composition_ICompositor2), shadow = IntPtr.Zero, group = IntPtr.Zero;
        float blur = 0; int count = 0;
        int made = UI_Composition_ICompositor2_Call.CreateDropShadow(compositor, &shadow);
        int kept = made < 0 ? made : UI_Composition_IDropShadow_Call.put_BlurRadius(shadow, 7);
        if (kept >= 0) kept = UI_Composition_IDropShadow_Call.get_BlurRadius(shadow, &blur);
        int grouped = UI_Composition_ICompositor2_Call.CreateAnimationGroup(compositor, &group);
        var animation = c.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, 0.5f);
        animation.Duration = TimeSpan.FromMilliseconds(1);
        IntPtr a = Ccw.Get(Shim.For(animation), Iids.UI_Composition_ICompositionAnimationBase), a2 = Ccw.Get(Shim.For(animation), Iids.UI_Composition_ICompositionAnimation2);
        var name = HString.Create("Opacity");
        int target = UI_Composition_ICompositionAnimation2_Call.put_Target(a2, name);
        int add = grouped < 0 ? grouped : UI_Composition_ICompositionAnimationGroup_Call.Add(group, a);
        if (add >= 0) add = UI_Composition_ICompositionAnimationGroup_Call.get_Count(group, &count);
        var visual = c.CreateSpriteVisual();
        IntPtr v = Ccw.Get(Shim.For(visual), Iids.UI_Composition_ICompositionObject2);
        int started = Ccw.QueryInterface(group, Iids.UI_Composition_ICompositionAnimationBase, out var b) < 0 ? -1 : UI_Composition_ICompositionObject2_Call.StartAnimationGroup(v, b);
        IntPtr plain = Ccw.Get(Shim.For(c), Iids.UI_Composition_ICompositor), factory = IntPtr.Zero, brush = IntPtr.Zero;
        int effect = UI_Composition_ICompositor_Call.CreateEffectFactory(plain, a, &factory);
        if (effect >= 0) effect = UI_Composition_ICompositionEffectFactory_Call.CreateBrush(factory, &brush);
        if (effect >= 0 && Ccw.QueryInterface(v, Iids.UI_Composition_ISpriteVisual, out var sprite) >= 0 && Ccw.QueryInterface(brush, Iids.UI_Composition_ICompositionBrush, out var any) >= 0)
            effect = UI_Composition_ISpriteVisual_Call.put_Brush(sprite, any);
        Check(effect == 0 && visual.Brush != null, $"an effect's brush on a visual: {effect:x8}, {visual.Brush?.GetType().Name}");
        /* an implicit animation, through IMap<String, ICompositionAnimationBase>, and the collection back from its visual */
        IntPtr implicitly = IntPtr.Zero, back = IntPtr.Zero, found = IntPtr.Zero;
        IntPtr map = IntPtr.Zero;
        byte replaced = 1; uint size = 0;
        int insert = UI_Composition_ICompositor2_Call.CreateImplicitAnimationCollection(compositor, &implicitly), lookup = -1;
        if (insert >= 0) insert = Ccw.QueryInterface(implicitly, UI_Composition_ImplicitAnimationCollection.MapIid, out map);
        if (insert >= 0)
        {
            insert = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, byte*, int>)(*(IntPtr**)map)[10])(map, name, a, &replaced);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)map)[7])(map, &size);
            lookup = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)map)[6])(map, name, &found);
        }
        int none = UI_Composition_ICompositionObject2_Call.get_ImplicitAnimations(v, &back);
        bool empty = back == IntPtr.Zero;
        int set = UI_Composition_ICompositionObject2_Call.put_ImplicitAnimations(v, implicitly);
        if (set >= 0) set = UI_Composition_ICompositionObject2_Call.get_ImplicitAnimations(v, &back);
        Check(insert == 0 && replaced == 0 && size == 1 && lookup == 0 && ReferenceEquals(Shim.UnoOf(found), animation) && none == 0 && empty && set == 0 &&
              Shim.UnoOf(back) != null && ReferenceEquals(Shim.UnoOf(back), Shim.UnoOf(implicitly)),
              $"implicit animations: insert {insert:x8} {replaced} {size}, lookup {lookup:x8}, none {none:x8} {empty}, set {set:x8}");
        Check(made == 0 && kept == 0 && blur == 7 && grouped == 0 && target == 0 && add == 0 && count == 1 && started == 0,
              $"composition of our own: shadow {made:x8} {kept:x8} {blur}, group {grouped:x8} {target:x8} {add:x8} {count}, started {started:x8}");
    }

    /* a compositor's objects through the ABI, as an application makes them: vectors, an easing function, an animation */
    static unsafe void WindowCompositor()
    {
        var shim = Shim.For(Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor);
        IntPtr compositor = Ccw.Get(shim, Iids.UI_Composition_ICompositor), easing = IntPtr.Zero, animation = IntPtr.Zero, frames = IntPtr.Zero, visual = IntPtr.Zero;
        int made = UI_Composition_ICompositor_Call.CreateCubicBezierEasingFunction(compositor, new(0.1f, 0.9f), new(0.2f, 1f), &easing);
        System.Numerics.Vector2 point = default, size = default;
        int read = made < 0 ? made : UI_Composition_ICubicBezierEasingFunction_Call.get_ControlPoint2(easing, &point);
        int anim = UI_Composition_ICompositor_Call.CreateVector2KeyFrameAnimation(compositor, &animation);
        int frame = anim < 0 ? anim : UI_Composition_IVector2KeyFrameAnimation_Call.InsertKeyFrame(animation, 1f, new(3f, 4f));
        int sprite = UI_Composition_ICompositor_Call.CreateSpriteVisual(compositor, &visual);
        int sized = -1;
        if (sprite >= 0 && Ccw.QueryInterface(visual, Iids.UI_Composition_IVisual, out var v) >= 0)
        {
            UI_Composition_IVisual_Call.put_Size(v, new(5f, 6f));
            sized = UI_Composition_IVisual_Call.get_Size(v, &size);
        }
        Check(made == 0 && read == 0 && point == new System.Numerics.Vector2(0.2f, 1f) && anim == 0 && frame == 0 && sized == 0 && size == new System.Numerics.Vector2(5f, 6f),
              $"a compositor's objects: easing {made:x8} {read:x8} {point}, key frame {anim:x8} {frame:x8}, size {sized:x8} {size}");
    }

    /* text of a page as values of the framework's types, by the names an application's metadata has for them */
    /* the pointer an application gets for a value of a class is that of the class's default interface, also where the class has
     * interfaces written by hand (Windows Terminal set an island's Content on IDesktopWindowXamlSourceNative) */
    static void DefaultInterfaces()
    {
        const string vector = "913337e9-11a1-4345-a3a2-4e7f956e222d", observable = "5917eb53-50b4-4a0d-b309-65862b3f1dbc";
        static Guid List(string kind, string element, Guid iid) => PInterface.Iid($"pinterface({{{kind}}};rc({element};{PInterface.Sig(iid)}))");
        var panel = new Mux.Controls.StackPanel();
        (string Name, ShimObject Shim, Guid Want)[] cases =
        [
            ("DesktopWindowXamlSource", new UI_Xaml_Hosting_DesktopWindowXamlSource(), Iids.UI_Xaml_Hosting_IDesktopWindowXamlSource),
            ("ResourceDictionary", new UI_Xaml_ResourceDictionary { UnoObject = new Mux.ResourceDictionary() }, Iids.UI_Xaml_IResourceDictionary),
            ("SwapChainPanel", new UI_Xaml_Controls_SwapChainPanel(), Iids.UI_Xaml_Controls_ISwapChainPanel),
            ("SurfaceImageSource", new UI_Xaml_Media_Imaging_SurfaceImageSource(), Iids.UI_Xaml_Media_Imaging_ISurfaceImageSource),
            ("UIElementCollection", new VectorShim(new AbiList<Mux.UIElement>(panel.Children), true, "Windows.UI.Xaml.Controls.UIElementCollection"),
             List(vector, "Windows.UI.Xaml.UIElement", Iids.UI_Xaml_IUIElement)),
            ("DependencyObjectCollection", new UI_Xaml_DependencyObjectCollection { UnoObject = new Mux.DependencyObjectCollection() },
             List(observable, "Windows.UI.Xaml.DependencyObject", Iids.UI_Xaml_IDependencyObject)),
            ("ItemCollection", new VectorShim(new AbiList<object>(new Mux.Controls.ListView().Items), false, "Windows.UI.Xaml.Controls.ItemCollection"),
             PInterface.Iid($"pinterface({{{observable}}};{VectorShim.ObjectSig})")),
        ];
        var wrong = cases.Where(c => Ccw.GetDefault(c.Shim) is var p && (p == IntPtr.Zero || p != Ccw.Get(c.Shim, c.Want))).Select(c => c.Name).ToArray();
        Check(wrong.Length == 0, $"default interfaces of {cases.Length} classes with interfaces written by hand: " + (wrong.Length == 0 ? "right" : "wrong for " + string.Join(", ", wrong)));
        Check(Values.Convert(-1, typeof(uint)) is uint.MaxValue && Values.Convert(7, typeof(uint)) is 7u && Values.Convert(-1, typeof(ulong)) is ulong.MaxValue,
              $"a default value of -1 for an unsigned property: {Values.Convert(-1, typeof(uint))}");
    }

    /* an application goes through a resource dictionary (Windows Terminal through its theme dictionaries) */
    static unsafe void DictionaryEntries()
    {
        var dictionary = new Mux.ResourceDictionary { ["a"] = 1.5, ["b"] = "text" };
        const string pair = "pinterface({02b51929-c1c4-4a7e-8940-0312b5c18500};cinterface(IInspectable);cinterface(IInspectable))";
        IntPtr first;
        var iterable = Ccw.Get(Shim.For(dictionary), PInterface.Iid($"pinterface({{faa585ea-6214-4217-afda-7f46de5869b3}};{pair})"));
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)iterable)[6])(iterable, &first);
        var got = new List<string>();
        byte more = 0;
        if (hr == 0) ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)first)[7])(first, &more);
        while (more != 0 && got.Count < 5)
        {
            IntPtr entry, key, value;
            hr |= ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)first)[6])(first, &entry);
            if (hr != 0) break;
            hr |= ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)entry)[6])(entry, &key);
            hr |= ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)entry)[7])(entry, &value);
            got.Add(FormattableString.Invariant($"{Boxing.Unbox(key)}={Boxing.Unbox(value)}"));
            ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)first)[8])(first, &more);
        }
        /* ThemeDictionaries is an IMap: get_Size and Insert on the pointer itself */
        IntPtr themes, light = Ccw.Get(Shim.For(new Mux.ResourceDictionary())), name = Boxing.Box("Light");
        uint size = 9;
        byte replaced = 9;
        var own = (IUI_Xaml_IResourceDictionary_Abi)Shim.For(dictionary);
        int map = own.get_ThemeDictionaries(&themes);
        map |= ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, byte*, int>)(*(IntPtr**)themes)[10])(themes, name, light, &replaced);
        map |= ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)themes)[7])(themes, &size);
        Check(map == 0 && size == 1 && replaced == 0 && dictionary.ThemeDictionaries.ContainsKey("Light"), $"ThemeDictionaries as a map: {map:x8}, {size} entries");

        got.Sort(StringComparer.Ordinal);
        Check(hr == 0 && got.SequenceEqual(["a=1.5", "b=text"]), $"the entries of a dictionary one after the other: {hr:x8} {string.Join(" ", got)}");
    }

    /* a property of type Uri gives the system's object */
    static unsafe void Uris()
    {
        const string text = "ms-appx:///Library/Themes/Generic.xaml";
        IntPtr p = Boxing.Box(new Uri(text)), h = IntPtr.Zero;
        int hr = p == IntPtr.Zero ? -1 : ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)p)[6])(p, &h);
        var back = hr == 0 ? HString.Read(h) : "";
        Check(hr == 0 && back == text && Boxing.Box(new Uri("a/b.xaml", UriKind.Relative)) == IntPtr.Zero, $"a Uri as an object: {hr:x8} {back}");

        /* and an application's object goes into such a property and comes back */
        var icon = new UI_Xaml_Controls_BitmapIconSource { UnoObject = new Mux.Controls.BitmapIconSource() };
        IntPtr same = IntPtr.Zero;
        IUI_Xaml_Controls_IBitmapIconSource_Abi abi = icon;
        int put = abi.put_UriSource(p), get = abi.get_UriSource(&same);
        var set = ((Mux.Controls.BitmapIconSource)icon.UnoObject).UriSource;
        IntPtr h2 = IntPtr.Zero;
        if (get == 0 && same != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)same)[6])(same, &h2);
        Check(put == 0 && get == 0 && set?.OriginalString == text && h2 != IntPtr.Zero && HString.Read(h2) == text, $"BitmapIconSource.UriSource: {put:x8} {get:x8} {set}");

        var items = Boxing.Box(new Mux.Controls.MenuFlyoutSubItem().Items);
        int menu = Ccw.QueryInterface(items, PInterface.Iid($"pinterface({{913337e9-11a1-4345-a3a2-4e7f956e222d}};rc(Windows.UI.Xaml.Controls.MenuFlyoutItemBase;" +
                                                            PInterface.Sig(Iids.UI_Xaml_Controls_IMenuFlyoutItemBase) + "))"), out var given);
        /* called on the pointer itself, as an application does */
        uint count = 9;
        int counted = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)items)[7])(items, &count);
        Check(menu == 0 && counted == 0 && count == 0, $"MenuFlyoutSubItem.Items: vector {menu:x8}, {counted:x8} {count} items");

        var rect = Boxing.Unbox(Boxing.Box(new Windows.Foundation.Rect(1, 2, 3, 4)));
        Check(rect is Windows.Foundation.Rect { X: 1, Y: 2, Width: 3, Height: 4 }, $"a Rect as an object and back: {rect}");

        /* the commands of a flyout: an observable vector of the interface; a list's change as an event's arguments */
        var commands = Boxing.Box(new Mux.Controls.CommandBarFlyout().PrimaryCommands);
        var element = PInterface.Sig(Iids.UI_Xaml_Controls_ICommandBarElement);
        int vector = Ccw.QueryInterface(commands, PInterface.Iid($"pinterface({{913337e9-11a1-4345-a3a2-4e7f956e222d}};{element})"), out _);
        int observable = Ccw.QueryInterface(commands, PInterface.Iid($"pinterface({{5917eb53-50b4-4a0d-b309-65862b3f1dbc}};{element})"), out _);
        Check(vector == 0 && observable == 0, $"CommandBarFlyout.PrimaryCommands: vector {vector:x8}, observable {observable:x8}");
        if (h != IntPtr.Zero) HString.Delete(h);
        if (p != IntPtr.Zero) Ccw.ComRelease(p);
    }

    /* which types of a XAML file are the application's own and get a stand-in */
    static void ApplicationTypes()
    {
        string[] own = ["CalculatorApp.Controls", "Microsoft.Terminal.UI", "Microsoft.Toolkit.Uwp.UI.Controls", "Microsoft.Graphics.Canvas.UI.Xaml", "Microsoft.UIKit",
                        "Microsoft.Xaml.Interactivity", "Microsoft.Xaml.Interactions.Core"],
                 framework = ["Windows.UI.Xaml.Controls", "Microsoft.UI.Xaml.Controls", "Microsoft.UI.Xaml.Controls.Primitives", "Microsoft.UI"];
        var wrong = own.Where(n => NativeControls.ApplicationType("using:" + n, "X") != n + ".X").Concat(framework.Where(n => NativeControls.ApplicationType("using:" + n, "X") != null)).ToArray();
        Check(wrong.Length == 0, "an application's own types by their namespace: " + (wrong.Length == 0 ? "right" : "wrong for " + string.Join(", ", wrong)));
    }

    /* every structure of a property goes to the ABI's and back (Uno's Duration has no member for its kind) */
    static void Structures()
    {
        (object Uno, Type Abi)[] values =
        [
            (new Mux.Duration(TimeSpan.FromSeconds(3)), typeof(UI_Xaml_Duration)), (Mux.Duration.Forever, typeof(UI_Xaml_Duration)), (Mux.Duration.Automatic, typeof(UI_Xaml_Duration)),
            (new Mux.Thickness(1, 2, 3, 4), typeof(UI_Xaml_Thickness)), (new Mux.CornerRadius(1, 2, 3, 4), typeof(UI_Xaml_CornerRadius)),
            (new Mux.GridLength(3, Mux.GridUnitType.Star), typeof(UI_Xaml_GridLength)), (Mux.GridLength.Auto, typeof(UI_Xaml_GridLength)),
            (new Mux.Media.Animation.RepeatBehavior(2.5), typeof(UI_Xaml_Media_Animation_RepeatBehavior)),
            (new Mux.Media.Animation.RepeatBehavior(TimeSpan.FromSeconds(4)), typeof(UI_Xaml_Media_Animation_RepeatBehavior)),
            (Mux.Media.Animation.RepeatBehavior.Forever, typeof(UI_Xaml_Media_Animation_RepeatBehavior)),
            (Mux.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromSeconds(5)), typeof(UI_Xaml_Media_Animation_KeyTime)),
            (new Mux.Media.Matrix(1, 2, 3, 4, 5, 6), typeof(UI_Xaml_Media_Matrix)),
            (new Windows.Foundation.Rect(1, 2, 3, 4), typeof(Foundation_Rect)), (Windows.UI.Color.FromArgb(1, 2, 3, 4), typeof(UI_Color)),
            (new Windows.UI.Text.FontWeight(700), typeof(UI_Text_FontWeight)),
        ];
        var wrong = new List<string>();
        foreach (var (uno, abi) in values)
            try { if (!Equals(StructConvert.ToUno(StructConvert.ToAbi(uno, abi), uno.GetType()), uno)) wrong.Add($"{uno.GetType().Name} {uno}: another value"); }
            catch (Exception e) { wrong.Add($"{uno.GetType().Name} {uno}: {e.Message}"); }
        Check(wrong.Count == 0, $"{values.Length} structures to the ABI and back: " + (wrong.Count == 0 ? "the same" : string.Join("; ", wrong)));
    }

    /* a file whose root is a panel with several children and lists of its own */
    static unsafe void PanelRoot()
    {
        const string xaml = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Height="40">
              <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/></Grid.ColumnDefinitions>
              <Border x:Name="First" Width="7"/>
              <TextBlock Grid.Column="1" Text="{Binding Width, ElementName=First}"/>
              <Border Grid.Column="2"/>
            </Grid>
            """;
        var grid = new Mux.Controls.Grid();
        XbfLoader.ApplyRootForTest(System.Xml.Linq.XElement.Parse(xaml), grid);
        var columns = string.Join(" ", grid.ColumnDefinitions.Select(c => $"{c.Width.Value}{c.Width.GridUnitType}"));
        var at = string.Join(" ", grid.Children.Select(c => Mux.Controls.Grid.GetColumn((Mux.FrameworkElement)c)));
        var text = grid.Children.Count == 3 ? (grid.Children[1] as Mux.Controls.TextBlock)?.Text : null;
        Check(columns == "1Auto 1Star 12Pixel" && at == "0 1 2" && text == "7" && grid.Height == 40 && grid.FindName("First") == (object)grid.Children[0],
              $"a file with a panel for its root: columns {columns}, children in {at}, bound text {text}, height {grid.Height}, by name {grid.FindName("First")?.GetType().Name}");

        UI_Xaml_GridLength auto, pixels;
        UI_Xaml_Duration forever;
        UI_Xaml_Thickness lengths;
        var g = (IUI_Xaml_IGridLengthHelperStatics_Abi)new UI_Xaml_GridLengthHelper_Factory();
        int hr = g.get_Auto(&auto) | g.FromPixels(5, &pixels) | ((IUI_Xaml_IDurationHelperStatics_Abi)new UI_Xaml_DurationHelper_Factory()).get_Forever(&forever) |
                 ((IUI_Xaml_IThicknessHelperStatics_Abi)new UI_Xaml_ThicknessHelper_Factory()).FromLengths(1, 2, 3, 4, &lengths);
        Check(hr == 0 && auto is { Value: 1, GridUnitType: 0 } && pixels is { Value: 5, GridUnitType: 1 } && forever.Type == 2 && lengths is { Left: 1, Top: 2, Right: 3, Bottom: 4 },
              $"static value helpers: {hr:x8}, Auto {auto.Value} {auto.GridUnitType}, 5 pixels {pixels.Value} {pixels.GridUnitType}, Forever {forever.Type}, thickness {lengths.Left} {lengths.Top} {lengths.Right} {lengths.Bottom}");
    }

    static void TextValues()
    {
        object?[] got = [NativeControls.TextValue("Int32", "3"), NativeControls.TextValue("System.UInt32", "4"), NativeControls.TextValue("System.Nullable`1<System.Int32>", "5"),
                         NativeControls.TextValue("Windows.Foundation.IReference`1<Double>", "1.5"), NativeControls.TextValue("Windows.UI.Xaml.Visibility", "Collapsed"),
                         NativeControls.TextValue("Windows.UI.Xaml.Media.Stretch", "UniformToFill"), NativeControls.TextValue("Windows.Foundation.Point", "0.8,0.3"),
                         NativeControls.TextValue("Contoso.Kind", "Large")];
        object?[] want = [3, 4u, 5, 1.5, Mux.Visibility.Collapsed, Mux.Media.Stretch.UniformToFill, new Windows.Foundation.Point(0.8, 0.3), null];
        Check(got.SequenceEqual(want), $"text as the framework's values: {string.Join(", ", got.Select(g => $"{g?.GetType().Name} {g}"))}");
    }

    /* theme dictionaries in files of their own keep the names they are referred to by */
    static void ThemeFiles()
    {
        const string ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
        System.Xml.Linq.XDocument File(string color) => System.Xml.Linq.XDocument.Parse($"<ResourceDictionary {ns}><SolidColorBrush x:Key='B' Color='{color}'/></ResourceDictionary>");
        var e = System.Xml.Linq.XElement.Parse($"<ResourceDictionary {ns}><ResourceDictionary.ThemeDictionaries><ResourceDictionary x:Key='Light' Source='ms-appx:///Themes/Light.xaml'/>" +
            "<ResourceDictionary x:Key='Default' Source='ms-appx:///Themes/Dark.xaml'/></ResourceDictionary.ThemeDictionaries></ResourceDictionary>");
        XbfLoader.InlineMerged(e, [("\\Files\\Themes\\Light.xbf", File("#FF010101")), ("\\Files\\Themes\\Dark.xbf", File("#FF020202"))], 0, "self-test", removeMissing: false);
        var d = (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load(e.ToString());
        byte? Red(string theme) => d.ThemeDictionaries.TryGetValue(theme, out var t) && ((Mux.ResourceDictionary)t).TryGetValue("B", out var b) ? (b as Mux.Media.SolidColorBrush)?.Color.R : null;
        Check(d.ThemeDictionaries.Count == 2 && Red("Light") == 1 && Red("Default") == 2, $"theme dictionaries in files of their own: {d.ThemeDictionaries.Count}, {Red("Light")}, {Red("Default")}");
    }

    /* a batch of animations completes on time although their element is in no window, as with the system's compositor; the value is
     * the last one. The Microsoft Store changes from its skeleton page when such batches are done. */
    static void BatchWithoutWindow()
    {
        var visual = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Border());
        var compositor = visual.Compositor;
        var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
        var completed = false;
        object? arguments = null;
        batch.Completed += (_, e) => { completed = true; arguments = e; };
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, 0.25f);
        animation.Duration = TimeSpan.FromMilliseconds(150);
        IntPtr v = Boxing.BoxAs(visual, Iids.UI_Composition_ICompositionObject), a = Boxing.BoxAs(animation, Iids.UI_Composition_ICompositionAnimation);
        var name = HString.Create("Opacity");
        int hr = UI_Composition_ICompositionObject_Call.StartAnimation(v, name, a);
        HString.Delete(name);
        batch.End();
        var early = completed;
        var msg = stackalloc byte[64];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!completed && clock.ElapsedMilliseconds < 5000)
        {
            while (PeekMessageW(msg, IntPtr.Zero, 0, 0, 1) != 0) _ = DispatchMessageW(msg);
            Thread.Sleep(5);
        }
        Check(hr == 0 && !early && completed && clock.ElapsedMilliseconds >= 100 && Math.Abs(visual.Opacity - 0.25f) < 0.001f,
              $"a batch without a window: {hr:x8}, completed {completed}{(early ? " too early" : "")}, opacity {visual.Opacity}");
        /* the application's handler asks for the arguments' own class, and refuses a CompositionObject */
        Check(arguments != null && Shim.TryFor(arguments)?.RuntimeClassName == "Windows.UI.Composition.CompositionBatchCompletedEventArgs",
              $"the batch's arguments: {(arguments == null ? "none" : Shim.TryFor(arguments)?.RuntimeClassName)}");
        Ccw.ComRelease(a);
        Ccw.ComRelease(v);
    }

    /* one animation on several elements, some of them in no window when it starts, and one that is paused meanwhile: when an element comes into
     * the window, nothing is thrown (Uno's compositor takes an animation only once), the other waiting animations are looked at, too, and all end */
    static void SharedWaitingAnimations()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var targetOf = typeof(Microsoft.UI.Composition.Visual).GetProperty("CompositionTarget", hidden)!;
        /* the self-test has no window: an object that takes every call stands in for the frames of one */
        var window = System.Reflection.DispatchProxy.Create(targetOf.PropertyType, typeof(NoFrames));
        var run = typeof(Mux.Media.WaitingAnimations).GetMethod("Run", hidden, new[] { targetOf.PropertyType })!;
        var count = typeof(Microsoft.UI.Composition.CompositionAnimation).GetProperty("StartedObjectCount", hidden)!;
        var frame = typeof(Microsoft.UI.Composition.CompositionAnimation).GetMethod("RaiseAnimationFrame", hidden)!;
        static Microsoft.UI.Composition.Visual Of(Mux.UIElement e) => Mux.Hosting.ElementCompositionPreview.GetElementVisual(e);
        var compositor = Of(new Mux.Controls.Border()).Compositor;
        void Enter(params Mux.UIElement[] elements) { foreach (var e in elements) targetOf.SetValue(Of(e), window); }
        Microsoft.UI.Composition.ScalarKeyFrameAnimation New()
        {
            var made = compositor.CreateScalarKeyFrameAnimation();
            made.InsertKeyFrame(1, 0.25f);
            made.Duration = TimeSpan.FromMilliseconds(120);
            return made;
        }
        void Start(Mux.UIElement e, Microsoft.UI.Composition.CompositionAnimation a)
        {
            Of(e).StartAnimation("Opacity", a);
            Mux.Media.WaitingAnimations.Add(a, Of(e));
        }
        /* what a frame of the window does, twice; the text of what it throws */
        string Frame()
        {
            try { for (int i = 0; i < 2; i++) run.Invoke(null, [window]); return "ok"; }
            catch (System.Reflection.TargetInvocationException e) { return e.InnerException!.GetType().Name; }
        }
        /* frames for up to a second, as a window has them (its time begins with the first one): it ends on every element, and not at once */
        bool Ends(Microsoft.UI.Composition.CompositionAnimation a, params Mux.UIElement[] on)
        {
            for (int i = 0; i < 100 && (int)count.GetValue(a)! > 0; i++) { frame.Invoke(a, null); Thread.Sleep(10); }
            return (int)count.GetValue(a)! == 0 && on.All(e => Math.Abs(Of(e).Opacity - 0.25f) < 0.001f);
        }
        void Case(string what, Func<(string, bool)> test)
        {
            try { var (thrown, ended) = test(); Check(thrown == "ok" && ended, $"{what}: {thrown}, {(ended ? "ended" : "NOT ended")}"); }
            catch (Exception e) { Check(false, $"{what}: {e.GetType().Name} {e.Message.Split('\n')[0]}"); }
        }
        Case("an animation waits on one element, then starts on one in the window", () =>
        {
            Mux.Controls.Border first = new(), second = new(), other = new();
            var a = New(); var b = New();
            Enter(second);
            Start(first, a); Start(second, a); Start(other, b);
            Enter(first, other);
            var thrown = Frame();
            return (thrown, Ends(a, first, second) & Ends(b, other));
        });
        Case("an animation runs on an element in the window, then waits on another", () =>
        {
            Mux.Controls.Border first = new(), second = new(), other = new();
            var a = New(); var b = New();
            Enter(second);
            Start(second, a); Start(first, a); Start(other, b);
            Enter(first, other);
            var thrown = Frame();
            return (thrown, Ends(a, first, second) & Ends(b, other));
        });
        Case("an animation waits on two elements, and the first one comes into the window", () =>
        {
            Mux.Controls.Border first = new(), second = new();
            var a = New();
            Start(first, a); Start(second, a);
            Enter(first);
            var thrown = Frame();
            var running = typeof(Microsoft.UI.Composition.Compositor).GetField("_runningAnimations", hidden)!.GetValue(compositor) as System.Collections.IDictionary;
            var frames = running!.Contains(a);
            return (thrown == "ok" && !frames ? "no frames" : thrown, Ends(a, first, second));
        });
        Case("an animation that is paused while it waits, and goes on in the window", () =>
        {
            Mux.Controls.Border first = new();
            var a = New();
            Start(first, a);
            var controller = Of(first).TryGetAnimationController("Opacity")!;
            controller.Pause();
            Enter(first);
            var thrown = Frame();
            controller.Resume();
            if (thrown == "ok") thrown = Frame();
            return (thrown, Ends(a, first));
        });
    }

    public class NoFrames : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            method?.ReturnType is { IsValueType: true } type && type != typeof(void) ? Activator.CreateInstance(type) : null;
    }

    /* a brush of a template is a template child by its name, as on Windows; a prepared connected animation is found once */
    static unsafe void TemplateBrushName()
    {
        var control = (Mux.Controls.ContentControl)Mux.Markup.XamlReader.Load("<ContentControl xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'><ContentControl.Template><ControlTemplate TargetType='ContentControl'><Border x:Name='Shape'>" +
            "<Border.Background><SolidColorBrush x:Name='Fill' Color='Red'/></Border.Background></Border></ControlTemplate></ContentControl.Template></ContentControl>");
        control.ApplyTemplate();
        var get = typeof(Mux.Controls.Control).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                                              .First(m => m.Name == "GetTemplateChild" && !m.IsGenericMethod);
        var shape = get.Invoke(control, ["Shape"]) as Mux.Controls.Border;
        var fill = get.Invoke(control, ["Fill"]);
        Check(shape != null && fill != null && ReferenceEquals(shape.Background, fill) && get.Invoke(control, ["None"]) == null,
              $"template children by name: {shape?.GetType().Name ?? "null"}, {fill?.GetType().Name ?? "null"}");

        var animation = ConnectedAnimations.Prepare("self-test");
        var found = ReferenceEquals(ConnectedAnimations.Find("self-test"), animation);
        ConnectedAnimations.Forget(animation);
        Check(found && ConnectedAnimations.Find("self-test") == null && Shim.TryFor(ConnectedAnimations.Service) != null, "a connected animation is found until it is started");
    }

    /* a NavigationView under a title bar its application draws into: the padding is worked out from the host's title bar alone */
    static void NavigationTitleBar()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var view = new Mux.Controls.NavigationView();
        view.ApplyTemplate();
        typeof(Mux.Controls.NavigationView).GetField("m_appliedTemplate", hidden)!.SetValue(view, true);
        var result = "ok";
        Mux.Controls.HostTitleBar.Set(32, true);
        try { typeof(Mux.Controls.NavigationView).GetMethod("UpdateTitleBarPadding", hidden)!.Invoke(view, null); }
        catch (System.Reflection.TargetInvocationException e) { result = e.InnerException!.GetType().Name; }
        finally { Mux.Controls.HostTitleBar.Set(0, false); }
        Check(result == "ok", $"NavigationView below the host's title bar: {result}");
    }

    /* WinUI's dictionary with others merged into it, one of them with values written as text, in a dictionary and in an element */
    static void MergedIntoControlsResources()
    {
        var e = System.Xml.Linq.XElement.Parse("<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' " +
            "xmlns:muxc='using:Microsoft.UI.Xaml.Controls'><ResourceDictionary.MergedDictionaries><muxc:XamlControlsResources><muxc:XamlControlsResources.MergedDictionaries>" +
            "<ResourceDictionary><Visibility x:Key='V'>Collapsed</Visibility><Duration x:Key='D'>0:0:0.3</Duration><x:String x:Key='S'>s</x:String></ResourceDictionary>" +
            "</muxc:XamlControlsResources.MergedDictionaries></muxc:XamlControlsResources></ResourceDictionary.MergedDictionaries></ResourceDictionary>");
        var d = XbfLoader.BuildDictionary(e, [e], "self-test");
        d.TryGetValue("V", out var v);
        d.TryGetValue("D", out var duration);
        d.TryGetValue("S", out var s);
        Check(v is Mux.Visibility.Collapsed && duration is Mux.Duration { TimeSpan.TotalMilliseconds: 300 } && s is "s",
              $"values as text, merged into WinUI's dictionary: {v ?? "null"}, {duration ?? "null"}, {s ?? "null"}");
        var page = System.Xml.Linq.XElement.Parse("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<Grid.Resources><Duration x:Key='D'>0:0:0.5</Duration></Grid.Resources></Grid>");
        XbfLoader.AliasResources(page);
        var grid = (Mux.Controls.Grid)Mux.Markup.XamlReader.Load(page.ToString());
        grid.Resources.TryGetValue("D", out var inside);
        Check(inside is Mux.Duration { TimeSpan.TotalMilliseconds: 500 }, $"a value as text in an element's resources: {inside ?? "null"}");
    }

    /* a dictionary named without a scheme is beside the file that names it, or above it, or from the package's root */
    static void RelativeFiles()
    {
        const string ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
        System.Xml.Linq.XDocument File(string key, string merged = "") => System.Xml.Linq.XDocument.Parse($"<ResourceDictionary {ns}>" +
            (merged == "" ? "" : $"<ResourceDictionary.MergedDictionaries>{merged}</ResourceDictionary.MergedDictionaries>") + $"<x:String x:Key='{key}'>v</x:String></ResourceDictionary>");
        var e = System.Xml.Linq.XElement.Parse($"<ResourceDictionary {ns}><ResourceDictionary.MergedDictionaries><ResourceDictionary Source='ms-appx:///Lib/Themes/All.xaml'/></ResourceDictionary.MergedDictionaries></ResourceDictionary>");
        XbfLoader.InlineMerged(e, [("\\Files\\Lib\\Themes\\All.xbf", File("all", "<ResourceDictionary Source='Icons.xaml'/><ResourceDictionary Source='../Up.xaml'/><ResourceDictionary Source='/Root.xaml'/>")),
            ("\\Files\\Lib\\Themes\\Icons.xbf", File("icons")), ("\\Files\\Lib\\Up.xbf", File("up")), ("\\Files\\Root.xbf", File("root"))], 0, "self-test", removeMissing: false);
        var d = (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load(e.ToString());
        var missing = "all icons up root".Split(' ').Where(k => !d.TryGetValue(k, out _)).ToList();
        Check(missing.Count == 0, $"dictionaries named without a scheme: missing {string.Join(", ", missing)}");
    }

    /* forms of markup that Windows reads and Uno's reader does not (MarkupShapes) */
    static void Markup()
    {
        var page = System.Xml.Linq.XElement.Parse("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<Grid.Resources><KeySpline x:Key='K'>0.1,0.9 0.2,1.0</KeySpline></Grid.Resources>" +
            "<Path><Path.Data><PathGeometry><PathGeometry.Figures><PathFigureCollection><PathFigure StartPoint='1,2'><PathFigure.Segments><PathSegmentCollection>" +
            "<LineSegment Point='3,4'/><LineSegment Point='5,6'/></PathSegmentCollection></PathFigure.Segments></PathFigure></PathFigureCollection></PathGeometry.Figures>" +
            "</PathGeometry></Path.Data></Path></Grid>");
        MarkupShapes.Rewrite(page);
        var grid = (Mux.Controls.Grid)Mux.Markup.XamlReader.Load(page.ToString());
        var spline = grid.Resources["K"] as Mux.Media.Animation.KeySpline;
        var figure = ((grid.Children[0] as Mux.Shapes.Path)?.Data as Mux.Media.PathGeometry)?.Figures.FirstOrDefault();
        Check(spline is { ControlPoint1: { X: > 0.09 and < 0.11, Y: > 0.89 and < 0.91 }, ControlPoint2: { X: > 0.19 and < 0.21, Y: 1 } } &&
              figure is { StartPoint: { X: 1, Y: 2 }, Segments.Count: 2 }, $"collections and splines written as elements: {spline?.ControlPoint1}, {spline?.ControlPoint2}, {figure?.Segments.Count} segments");
    }

    /* the tables of all classes are ready on a thread with 256 KB of stack: an application's main thread has 1 MB for everything */
    static void SmallStack()
    {
        Exception? failure = null;
        int classes = 0, interfaces = 0;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var name in FactoryTable.Create.Keys)
                {
                    classes++;
                    interfaces += (ClassTable.Interfaces(name)?.Length ?? 0) + (ClassTable.Factory(name)?.Length ?? 0);
                }
            }
            catch (Exception e) { failure = e; }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        Check(failure == null && classes > 800 && interfaces > classes, $"the tables of {classes} classes on a small stack: {interfaces} interfaces{(failure == null ? "" : ", " + failure.Message)}");
    }

    /* the classes Windows and WinUI 2 both have: Windows' unless the page, or the code, names WinUI 2's */
    static void DoubleNames()
    {
        var page = System.Xml.Linq.XElement.Parse("<StackPanel xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:m='using:Microsoft.UI.Xaml.Controls'>" +
                                                  "<ProgressBar/><m:ProgressBar/><m:TreeView/><TwoPaneView/></StackPanel>");
        var before = Shim.For(new Mux.Controls.TreeViewItem()).RuntimeClassName;
        WinUi2.Mark(page, XbfLoader.shimNamespace);
        var marked = page.Elements().Select(e => e.Attributes().Any(a => a.Name.LocalName == "WinUi2.Kind")).ToArray();
        page.Elements().ElementAt(1).Name = page.Name.Namespace + "ProgressBar";
        page.Elements().ElementAt(2).Name = page.Name.Namespace + "TreeView";
        var built = (Mux.Controls.StackPanel)Mux.Markup.XamlReader.Load(page.ToString());
        var names = built.Children.Select(c => Shim.For(c).RuntimeClassName).ToList();
        names.Add(Shim.For(new Mux.Controls.TreeViewItem()).RuntimeClassName);
        Check(marked.SequenceEqual([false, true, true, false]) && before == "Windows.UI.Xaml.Controls.TreeViewItem" &&
              names.SequenceEqual(["Windows.UI.Xaml.Controls.ProgressBar", "Microsoft.UI.Xaml.Controls.ProgressBar", "Microsoft.UI.Xaml.Controls.TreeView",
                                   "Windows.UI.Xaml.Controls.TwoPaneView", "Microsoft.UI.Xaml.Controls.TreeViewItem"]),
              $"classes that Windows and WinUI 2 both have: {before}; {string.Join(", ", names)}");
    }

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
            ApplicationXamlReader();
            RoutedEventBoxing();
            GuidValues();
            LargeSurfaceBrush();
            PanelSwapChain();
            TextDocumentObjects();
            TypedMathematics();
            TypedMathematicsColor();
            AcceleratorHook();
            StreamPictures();
            TimesInResources();
            TemplateSetterTargets();
            TemplateSetterInSubmenu();
            AliasesPerTheme();
            TemplateThemeResources();
            FocusOperations();
            AccentColors();
            TitleBarButtons();
            RedrawTest.Run(Check);
            AcrylicBrushes();
            AcrylicFallback();
            VectorViews();
            ListClasses();
            EarlyDates();
            ListInTemplate();
            RelativeAddresses();
            TriggerWithConverter();
            TemplateBindingAsContent();
            PartsOfTemplate();
            TextToSystemEnum();
            TextsOfUid();
            HandlerRemovedWhileRaising();
            HandlersOfRoutedEvents();
            SemanticZooms();
            OwnTriggerInTemplate();
            InheritedMembersOfApplication();
            AttachedPropertiesOfAPage();
            NullableProperties();
            PeerOfOwner();
            BringIntoViewDistance();
            ListOfApplicationAsObject();
            BaseObjectAfterFields();
            PrefixesOfTwoFiles();
            AttachedListsOfApplication();
            StateNamesHeldBack();
            SetterOfHeldBack();
            OrderOfHeldBack();
            ValueOfOwnType();
            TextOfOwnObjects();
            PlacesOfElements();
            FormulasOfTheTarget();
            ContainersOfThePackage();
            TimesOfOwnProperties();
            LinkToPlayer();
            IconUnderTwoNumbers();
            OverridesOfChanges();
            BindingsOfADictionary();
            NamedTemplatesOfADictionary();
            ExpressionTexts();
            AnimatedClipSize();
            ResourcesOfPlainObjects();
            ItemsAsAnObject();
            ListsOfObjects();
            PromisedInterfaces();
        CompositorAsDevice();
        StandInCommand();
        StandInDrawing();
        RelativeSizes();
        BrushDefaults();
        ThemedBrushes();
        ShorterListeners();
        SurfaceSources();
        RootAttributesFindObject();
            ListsOfValues();
            ScrollPositionOfAViewer();
            DatesAndTimes();
            SurfaceDrawnWithDirect2D();
            ValuesOfAnEffect();
            PageWithoutContent();
            QuestionsToMetadata();
            SettersOfWinUi2();
            PropertyOfWinUi2Library();
            MergedClassOneByOne();
            ComposedInner();
            CollectionObject();
            UnhandledExceptionEvent();
            StructValues();
            FrameworkLists();
            BoldFace();
            NativeListTest.Run(Check);
            Overloads();
            Navigation();
            DoubleNames();
            SmallStack();
            Markup();
            ThemeFiles();
        RelativeFiles();
        MergedIntoControlsResources();
        NavigationTitleBar();
        TemplateBrushName();
        BatchWithoutWindow();
        SharedWaitingAnimations();
            TextValues();
            DefaultInterfaces();
            ApplicationTypes();
            DictionaryEntries();
            Uris();
            Structures();
            PanelRoot();
            WindowCompositor();
            OwnComposition();
            Layouts();
            WrapGridPanelTest.Run(Check);
            /* the members of Uno's the start focus uses, so that an update of Uno breaks this test and not the focus */
            Check(StartFocus.Missing.Length == 0, "start focus, Uno's VisualTree.GetFocusManagerForElement, FocusManager.SetWindowFocus(bool, bool), " +
                  "InputManager.LastInputDeviceType and FocusManager.TabLeavesContent: " + (StartFocus.Missing.Length == 0 ? "found" : "missing " + StartFocus.Missing));
            Check(FocusRect.Missing.Length == 0, "focus rectangle, Uno's FocusManager.UpdateFocusRect(FocusNavigationDirection, bool): " +
                  (FocusRect.Missing.Length == 0 ? "found" : "missing " + FocusRect.Missing));
            Rows();
            SourceBindings();
            ConditionalNamespaces();
            TimerHandlers();
        }
        catch (Exception e)
        {
            Check(false, $"exception: {e}");
        }
        lines.Add($"{lines.Count - failures} ok, {failures} failed");
        File.WriteAllLines(file, lines);
        return failures;
    }

    /* conditional XAML: of a present/not-present pair exactly one branch stays */
    static void ConditionalNamespaces()
    {
        const string plain = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        /* the shim's present policy, not Windows': every query but the contract one counts as absent, so for a type
         * that exists at the claimed contract Windows takes the IsTypePresent branch and the shim the fallback */
        var xaml = System.Xml.Linq.XElement.Parse($"""
            <Grid xmlns="{plain}"
                  xmlns:c7="{plain}?IsApiContractPresent(Windows.Foundation.UniversalApiContract,7)"
                  xmlns:n7="{plain}?IsApiContractNotPresent(Windows.Foundation.UniversalApiContract,7)"
                  xmlns:t="{plain}?IsTypePresent(Windows.UI.Xaml.Controls.ColorPicker)"
                  xmlns:nt="{plain}?IsTypeNotPresent(Windows.UI.Xaml.Controls.ColorPicker)"
                  xmlns:np="{plain}?IsPropertyNotPresent(Windows.UI.Xaml.Controls.Control, CornerRadius)">
                <c7:Border Name="a"/><n7:Border Name="b"/><t:Border Name="c"/><nt:Border Name="d"/><Border Name="e" np:Tag="f"/>
            </Grid>
            """);
        XbfLoader.ResolveConditionalNamespaces(xaml);
        var names = string.Join(",", xaml.Elements().Select(e => e.Name.NamespaceName == plain ? (string?)e.Attribute("Name") : "?"));
        Check(names == "a,d,e", $"conditional namespaces: the contract's present branch, the type's and the property's not-present branches stay: {names}");
        Check((string?)xaml.Elements().Last().Attribute("Tag") == "f", "conditional namespaces: a not-present attribute of an absent property stays");
    }

    /* DispatcherTimer: a removed Tick handler is released and the timer's own state is read back */
    static void TimerHandlers()
    {
        var timer = (IUI_Xaml_IDispatcherTimer_Abi)new UI_Xaml_DispatcherTimer();
        int calls = 0;
        var iid = new Guid("c50898f6-c536-5f47-8583-8b2c2438a13b");   /* EventHandler<Object> */
        var handler = new NativeDelegate(iid, (s, a) => calls++);
        var p = Ccw.Get(handler, iid);
        long token = 0, again = 0, ticks = 0;
        byte enabled = 1;
        int add = timer.add_Tick(p, &token), add2 = timer.add_Tick(p, &again);
        int remove = timer.remove_Tick(token), unknown = timer.remove_Tick(token);
        Check(add == 0 && add2 == 0 && token != again && remove == 0 && unknown == 0,
              $"DispatcherTimer: Tick handlers are added with tokens of their own and removed, a removal twice is no error: {add:x} {add2:x} {remove:x} {unknown:x}");
        timer.put_Interval(TimeSpan.FromMilliseconds(250).Ticks);
        int interval = timer.get_Interval(&ticks), isEnabled = timer.get_IsEnabled(&enabled);
        Check(interval == 0 && ticks == TimeSpan.FromMilliseconds(250).Ticks && isEnabled == 0 && enabled == 0,
              $"DispatcherTimer: Interval reads back and a timer not started is not enabled: {interval:x} {ticks} {isEnabled:x} {enabled}");
        timer.Start();
        timer.get_IsEnabled(&enabled);
        timer.Stop();
        Check(enabled == 1, "DispatcherTimer: a started timer is enabled");
        timer.remove_Tick(again);
        Ccw.ComRelease(p);
    }

    /* A generated body calls the Uno method of the same name, number and kinds of parameters; with none it answers
     * E_NOTIMPL, with several Reflect.Call may take the wrong one. So each overloaded method has exactly one, a body
     * written by hand, or is listed here with the reason. */
    static readonly Dictionary<string, string> knownOverloads = new()
    {
        ["Windows.UI.Composition.CompositionEasingFunction.CreateStepEasingFunctionWithStepCount"] = "Uno's statics take no owner; E_NOTIMPL (the compositor's own method works)",
        ["Windows.UI.Input.PointerPoint.GetCurrentPointTransformed"] = "the application gets its points from events; E_NOTIMPL",
        ["Windows.UI.Input.PointerPoint.GetIntermediatePointsTransformed"] = "the same",
    };

    /* the tree of the probe's session groupstickybutton, and what Windows 10 19045 gives for it */
    static void HitOrder()
    {
        static Mux.Controls.Border Square(string name, double size, int z, bool visible)
        {
            var b = new Mux.Controls.Border
            {
                Name = name, Width = size, Height = size, IsHitTestVisible = visible, Background = new Mux.Media.SolidColorBrush(Microsoft.UI.Colors.LightGray),
                HorizontalAlignment = Mux.HorizontalAlignment.Left, VerticalAlignment = Mux.VerticalAlignment.Top,
            };
            Mux.Controls.Canvas.SetZIndex(b, z);
            return b;
        }
        var root = new Mux.Controls.Grid { Name = "root", Width = 200, Height = 200 };
        root.Children.Add(Square("raised", 20, 1, true));
        var back = Square("back", 100, 0, true);
        back.Child = Square("inner", 50, 0, true);
        root.Children.Add(back);
        root.Children.Add(new Mux.Controls.Grid { Name = "empty" });
        root.Children.Add(Square("untouchable", 100, 0, false));
        root.Measure(new Windows.Foundation.Size(200, 200));
        root.Arrange(new Windows.Foundation.Rect(0, 0, 200, 200));
        string Names(Windows.Foundation.Rect area, bool all) =>
            string.Join(" ", UI_Xaml_Media_VisualTreeHelper_Factory.Hits(area, root, all).Select(e => ((Mux.FrameworkElement)e).Name));
        int[] places = [10, 40, 80, 150, 250];
        var got = string.Join("; ", places.Select(p => Names(new(p, p, 0, 0), false) + "; " + Names(new(p, p, 0, 0), true))) +
                  "; " + Names(new(40, 40, 100, 100), false);
        Check(got == "raised inner back root; raised empty inner back root; inner back root; empty inner back root; back root; empty back root; ; empty root; ; ; inner back root",
              $"elements in host coordinates, the order of Windows 10: {got}");
        /* margins, turned elements and clips: only in a window (outside a live tree Uno's TransformToVisual is the identity),
         * so the probe's session has them */
    }

    /* the first element VisualTreeHelper.FindElementsInHostCoordinates gives an application for a point */
    static unsafe (IntPtr First, int Hr) FirstHit(Mux.UIElement root, float x, float y)
    {
        IUI_Xaml_Media_IVisualTreeHelperStatics_Abi tree = new UI_Xaml_Media_VisualTreeHelper_Factory();
        IntPtr subtree = Ccw.Get(Shim.For(root), Iids.UI_Xaml_IUIElement), hits = IntPtr.Zero, iterator = IntPtr.Zero, first = IntPtr.Zero;
        byte any = 0;
        int hr = tree.FindElementsInHostCoordinatesPoint(new Foundation_Point { X = x, Y = y }, subtree, &hits);
        if (hr == 0) hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)hits)[6])(hits, &iterator);     /* First */
        if (hr == 0) hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)iterator)[7])(iterator, &any);     /* HasCurrent */
        if (hr == 0 && any != 0) hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)iterator)[6])(iterator, &first);     /* Current */
        if (iterator != IntPtr.Zero) Ccw.ComRelease(iterator);
        if (hits != IntPtr.Zero) Ccw.ComRelease(hits);
        Ccw.ComRelease(subtree);
        return (first, hr);
    }

    static unsafe void Overloads()
    {
        /* two of the same number of parameters, both structs: the second is taken for a Rect */
        Foundation_Rect a = new() { X = 0, Y = 0, Width = 10, Height = 10 }, b = new() { X = 20, Y = 30, Width = 5, Height = 5 }, union, withPoint;
        IUI_Xaml_IRectHelperStatics_Abi rects = new UI_Xaml_RectHelper_Factory();
        int hr = rects.UnionWithRect(a, b, &union);
        hr |= rects.UnionWithPoint(a, new Foundation_Point { X = 20, Y = 30 }, &withPoint);
        Check(hr == 0 && (union.Width, union.Height) == (25f, 35f) && (withPoint.Width, withPoint.Height) == (20f, 30f),
              $"overloads told apart by their structs: {hr:x8}, {union.Width}x{union.Height} with a rectangle, {withPoint.Width}x{withPoint.Height} with a point");
        var inner = new Mux.Controls.Border { Width = 20, Height = 20, Background = new Mux.Media.SolidColorBrush(Microsoft.UI.Colors.Red),
                                              HorizontalAlignment = Mux.HorizontalAlignment.Left, VerticalAlignment = Mux.VerticalAlignment.Top };
        var outer = new Mux.Controls.Grid { Width = 100, Height = 100 };
        outer.Children.Add(inner);
        outer.Measure(new Windows.Foundation.Size(100, 100));
        outer.Arrange(new Windows.Foundation.Rect(0, 0, 100, 100));
        var (at, atHr) = FirstHit(outer, 5, 5);
        var (beside, besideHr) = FirstHit(outer, 60, 60);
        IntPtr same = Ccw.Get(Shim.For(inner), Iids.UI_Xaml_IUIElement);
        Check(atHr == 0 && besideHr == 0 && at == same && beside == IntPtr.Zero,
              $"elements in host coordinates: the element at the point first, none beside it: {atHr:x8} {at == same}, {besideHr:x8} {beside == IntPtr.Zero}");
        Ccw.ComRelease(same);
        if (at != IntPtr.Zero) Ccw.ComRelease(at);
        if (beside != IntPtr.Zero) Ccw.ComRelease(beside);
        HitOrder();

        var overloads = ClassTable.Overloads().ToList();
        int written = 0, byKind = 0;
        var wrong = new List<string>();
        var known = new HashSet<string>();
        foreach (var (shim, iface, abi, className, method, arguments) in overloads)
        {
            var map = shim.GetInterfaceMap(iface);
            var i = Array.FindIndex(map.InterfaceMethods, m => m.Name == abi);
            if (i >= 0 && map.TargetMethods[i].DeclaringType is { IsInterface: false }) { written++; continue; }
            var found = Reflect.Candidates(className, shim.Name.EndsWith("_Factory", StringComparison.Ordinal), method, arguments.Length);
            if (found.Count == 1) continue;
            if (found.Count(m => m.GetParameters().Zip(arguments).All(p => Reflect.Fits(p.First.ParameterType, p.Second))) == 1) { byKind++; continue; }
            if (knownOverloads.ContainsKey($"{className}.{abi}")) { known.Add($"{className}.{abi}"); continue; }
            wrong.Add($"{className}.{abi}({string.Join(", ", arguments.Select(a => a.Name))}): {found.Count} Uno methods" +
                      string.Concat(found.Select(m => $" [{string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))}]")));
        }
        Check(wrong.Count == 0, $"overloaded methods: {overloads.Count}, {written} written by hand, {known.Count} listed, {byKind} told apart by their arguments, the others with one Uno method each" +
              string.Concat(wrong.Select(w => "\n       " + w)));
        Check(known.Count == knownOverloads.Count, $"every listed overload is still needed: {string.Join(", ", knownOverloads.Keys.Except(known))}");
    }

    /* bindings whose source is a resource, as XbfKit writes them */
    static void SourceBindings()
    {
        System.Xml.Linq.XNamespace shim = "using:XamlShim.Abi";
        var xaml = System.Xml.Linq.XElement.Parse("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <TextBlock><TextBlock.Text><Binding Source="{StaticResource Words}" Path="Length" /></TextBlock.Text></TextBlock>
              <ContentControl><ContentControl.Tag><Binding Source="{StaticResource Words}" /></ContentControl.Tag></ContentControl>
              <ListView><ListView.ItemsSource><Binding Source="{StaticResource Letters}" /></ListView.ItemsSource></ListView>
            </Grid>
            """);
        SourceBinding.Rewrite(xaml, shim);
        var page = new Mux.Controls.Page();
        page.Resources["Words"] = "four";
        page.Resources["Letters"] = new Mux.Data.CollectionViewSource { Source = new List<string> { "a", "b" } };
        using (RootBinding.Begin(page))
        {
            var grid = (Mux.Controls.Grid)Mux.Markup.XamlReader.Load(xaml.ToString());
            Check((grid.Children[0] as Mux.Controls.TextBlock)?.Text == "4" && (grid.Children[1] as Mux.FrameworkElement)?.Tag as string == "four",
                  $"a binding has a resource of the page as its source: {(grid.Children[0] as Mux.Controls.TextBlock)?.Text}");
            Check(grid.Children[2] is Mux.Controls.ListView { ItemsSource: Mux.Data.ICollectionView, Items.Count: 2 }, "a list bound to a CollectionViewSource gets its view");
        }
        var view = System.Xml.Linq.XElement.Parse("""<CollectionViewSource xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" IsSourceGrouped="True" ItemsPath="Items" />""");
        SourceBinding.Rewrite(view, shim);
        var source = Mux.Markup.XamlReader.Load(view.ToString()) as Mux.Data.CollectionViewSource;
        Check(source is { IsSourceGrouped: true, ItemsPath.Path: "Items" }, $"a CollectionViewSource has its ItemsPath: {source?.ItemsPath?.Path}");

        var second = new System.Collections.ObjectModel.ObservableCollection<string> { "b" };
        var grouped = new Mux.Data.CollectionViewSource { IsSourceGrouped = true, Source = new List<object> { new List<string>(), second } }.View;
        CollectionViews.Track(grouped);
        var changing = new Mux.Controls.ListView();
        changing.ItemsSource = grouped;
        second.Add("c");
        bool anew = changing.RefreshOnCollectionChanged;
        changing.ItemsSource = new List<string> { "x" };
        var bound = new Mux.Controls.ListView { ItemsSource = grouped };
        second.Add("d");
        Check(bound.RefreshOnCollectionChanged, "also a list that got the view from a binding of its own");
        Check(anew && !changing.RefreshOnCollectionChanged, $"a list makes its rows anew for a change after the first group, and no longer with another source: {anew}, {changing.RefreshOnCollectionChanged}");

        var pair = new Mux.Data.CollectionViewSource { IsSourceGrouped = true, Source = new List<object> { new List<string> { "a" }, new List<string> { "b", "c" } } }.View;
        var (leaving, staying) = (new Mux.Controls.ListView { ItemsSource = pair }, new Mux.Controls.ListView { ItemsSource = pair });
        leaving.SelectedIndex = 2;
        bool both = staying.SelectedIndex == 2;
        leaving.ItemsSource = new List<string> { "x" };
        Check(both && leaving.SelectedIndex == -1 && leaving.SelectedItem == null && pair.CurrentPosition == -1 && staying.SelectedIndex == -1,
              $"a list that gets another source selects nothing, nor does the view it had: {leaving.SelectedIndex}, {pair.CurrentPosition}, {staying.SelectedIndex}");

        NewSources();

        var list = new Mux.Controls.ListView { ItemsSource = new List<string> { "x", "y", "z" }, SelectedIndex = 2 };
        var letters = new Mux.Data.CollectionViewSource { Source = new List<string> { "a", "b" } };
        list.ItemsSource = letters.View;
        Check(list.SelectedIndex == 0 && letters.View.CurrentPosition == 0, $"a list with a selection takes over the current item of a new view: {list.SelectedIndex}, {letters.View.CurrentPosition}");
    }

    /* SelectionChanged at a new source, once the new items are there: the old item goes, then the view's current item comes */
    static void NewSources()
    {
        static List<string> Some(string name, int count) => Enumerable.Range(0, count).Select(n => name + n).ToList();
        static Mux.Data.ICollectionView View(string a, string b) =>
            new Mux.Data.CollectionViewSource { IsSourceGrouped = true, Source = new List<object> { Some(a, 3), Some(b, 3) } }.View;

        var list = new Mux.Controls.ListView { ItemsSource = View("a", "b"), SelectedIndex = 4 };
        var told = new List<string>();
        Action? then = null;
        list.SelectionChanged += (_, e) =>
        {
            told.Add($"{string.Join("+", e.RemovedItems)}>{string.Join("+", e.AddedItems)} of {list.Items.Count}");
            (var act, then) = (then, null);
            act?.Invoke();
        };
        then = () => list.SelectedIndex = 4;
        list.ItemsSource = Some("new", 7);
        Check(list.SelectedItem is "new4" && list.SelectedIndex == 4 && told.SequenceEqual(["b1> of 7", ">new4 of 7"]),
              $"a handler that selects again has the new items: {list.SelectedItem} at {list.SelectedIndex}; {string.Join(", ", told)}");

        var third = Some("third", 2);
        list.ItemsSource = View("a", "b");
        list.SelectedIndex = 4;
        then = () => list.ItemsSource = third;
        list.ItemsSource = View("c", "d");
        Check(ReferenceEquals(list.ItemsSource, third) && list.Items.Count == 2 && list.Items[1] is "third1" && list.SelectedIndex == -1 && list.SelectedItem == null,
              $"a handler that gives the list another source: {list.Items.Count} items, {list.SelectedIndex}");

        list.ItemsSource = View("a", "b");
        list.SelectedIndex = 4;
        told.Clear();
        var other = View("c", "d");
        other.MoveCurrentToPosition(4);
        int moved = 0;
        other.CurrentChanged += (_, _) => moved++;
        list.ItemsSource = other;
        Check(list.SelectedItem is "d1" && list.SelectedIndex == 4 && other.CurrentPosition == 4 && moved == 0 && told.SequenceEqual(["b1> of 6", ">d1 of 6"]),
              $"a new view with its current item at the same index: {list.SelectedItem}, {other.CurrentPosition}, moved {moved} times; {string.Join(", ", told)}");

        list.ItemsSource = View("a", "b");
        list.SelectedIndex = 4;
        told.Clear();
        other = View("c", "d");
        other.MoveCurrentToPosition(4);
        then = () => { if (list.SelectedIndex == -1) list.SelectedIndex = 0; };
        list.ItemsSource = other;
        Check(list.SelectedItem is "d1" && list.SelectedIndex == 4 && other.CurrentPosition == 4 && told.SequenceEqual(["b1> of 6", ">c0 of 6", "c0>d1 of 6"]),
              $"a handler that selects the first does not move the new view: {list.SelectedItem}, {other.CurrentPosition}; {string.Join(", ", told)}");

        told.Clear();
        other = View("c", "d");
        other.MoveCurrentToPosition(4);
        list.ItemsSource = other;
        Check(list.SelectedIndex == 4 && told.Count == 0, $"and with an equal item there: {list.SelectedIndex}, {told.Count} events");
        list.ItemsSource = View("c", "d");
        Check(list.SelectedItem is "c0" && told.SequenceEqual(["d1>c0 of 6"]), $"an equal item there, another one current: {list.SelectedItem}; {string.Join(", ", told)}");

        list.SelectionMode = Mux.Controls.ListViewSelectionMode.Multiple;
        list.SelectedItems.Clear();
        list.SelectedItems.Add("c1");
        list.SelectedItems.Add("d1");
        told.Clear();
        list.ItemsSource = Some("new", 7);
        Check(list.SelectedItems.Count == 0 && list.SelectedIndex == -1 && told.SequenceEqual(["c1+d1> of 7"]), $"several selected items: {list.SelectedItems.Count}; {string.Join(", ", told)}");

        var box = new Mux.Controls.ComboBox { SelectedIndex = 1 };
        box.ItemsSource = Some("x", 3);
        var (late, count) = (box.SelectedItem, 0);
        box.SelectionChanged += (_, _) => count++;
        box.ItemsSource = Some("y", 3);
        Check(late is "x1" && box.SelectedIndex == -1 && box.SelectedItem == null && count == 1, $"a ComboBox: {late} once there are items, then {box.SelectedIndex} with {count} events");
    }

    /* the rows of a list without styles of the application's own */
    static void Rows()
    {
        var partly = new Mux.Style(typeof(Mux.Controls.ListViewItem));
        partly.Setters.Add(new Mux.Setter(Mux.FrameworkElement.TagProperty, "partly"));
        foreach (var row in new Mux.Controls.ContentControl[] { new Mux.Controls.ListViewItem(), new Mux.Controls.GridViewItem(), new Mux.Controls.ListViewItem { Style = partly } })
        {
            row.Content = "text";
            row.Width = 300;
            row.ApplyTemplate();
            row.Measure(new Windows.Foundation.Size(300, 100));
            row.Arrange(new Windows.Foundation.Rect(0, 0, 300, 44));
            var root = Mux.Media.VisualTreeHelper.GetChildrenCount(row) > 0 ? Mux.Media.VisualTreeHelper.GetChild(row, 0) : null;
            Check(root is Mux.Controls.Panel { Background: not null } or Mux.Controls.Border { Background: not null }, $"a {row.Tag} {row.GetType().Name} takes clicks beside its content: {root?.GetType().Name}");
            if (row is Mux.Controls.ListViewItem)
                Check((root as Mux.FrameworkElement)?.FindName("ContentPresenter") is Mux.FrameworkElement { Margin.Left: 12 }, "its content starts 12 in");
            /* WinUI 2 has a style with the same key, whose content is stretched */
            if (row is Mux.Controls.ListViewItem) Check(row.HorizontalContentAlignment == Mux.HorizontalAlignment.Left, "the system's row style, not WinUI 2's");
        }
        foreach (var (mode, clickable, expected) in new[] { (Mux.Controls.ListViewSelectionMode.None, false, "Normal"), (Mux.Controls.ListViewSelectionMode.None, true, "PointerOver"),
                                                            (Mux.Controls.ListViewSelectionMode.Single, false, "PointerOver") })
        {
            /* no window here, so the list makes no rows: the row is told its list as the list would */
            var list = new Mux.Controls.ListView { SelectionMode = mode, IsItemClickEnabled = clickable };
            var row = new Mux.Controls.ListViewItem { Content = "text" };
            row.ApplyTemplate();
            row.Measure(new Windows.Foundation.Size(100, 100));
            var owner = typeof(Mux.Controls.ItemsControl).GetProperty("ItemsControlForItemContainerProperty", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            row.SetValue((Mux.DependencyProperty)owner!.GetValue(null)!, new WeakReference<Mux.Controls.ItemsControl>(list));
            Mux.VisualStateManager.GoToState(row, "PointerOver", false);
            var state = Mux.Media.VisualTreeHelper.GetChildrenCount(row) == 0 ? "no row" :
                Mux.VisualStateManager.GetVisualStateGroups((Mux.FrameworkElement)Mux.Media.VisualTreeHelper.GetChild(row, 0)).First(g => g.Name == "CommonStates").CurrentState?.Name;
            Check(state == expected, $"under the pointer, a row of a list with selection {mode}{(clickable ? " and clicks" : "")}: {state}");
        }
        /* with the keyboard's focus the focus rectangle shows the selection, after a click the tile's own outline does */
        var tile = new Mux.Controls.GridViewItem { Content = "text" };
        tile.ApplyTemplate();
        tile.Measure(new Windows.Foundation.Size(100, 100));
        var outline = Mux.Media.VisualTreeHelper.GetChildrenCount(tile) == 0 ? null : (Mux.Media.VisualTreeHelper.GetChild(tile, 0) as Mux.FrameworkElement)?.FindName("BorderRectangle") as Mux.FrameworkElement;
        Mux.VisualStateManager.GoToState(tile, "Selected", false);
        Mux.VisualStateManager.GoToState(tile, "Focused", false);
        var keyed = outline?.Visibility;
        Mux.VisualStateManager.GoToState(tile, "PointerFocused", false);
        Check(keyed == Mux.Visibility.Collapsed && outline?.Visibility == Mux.Visibility.Visible, $"a selected tile's outline with the keyboard's focus: {keyed}, after a click: {outline?.Visibility}");
    }

    /* the extended title bar: what moves the window, the colours the application sets, and the overlay's layout */
    /* who gets a press where something lies over the title bar element: only in a window (LayersProbe.cpp of WineExplorer) */
    static void TitleBarButtons()
    {
        Check(TitleBarHost.InDragArea(400, 800, () => true) && !TitleBarHost.InDragArea(400, 800, () => false), "the title bar element decides in the strip");
        Check(TitleBarHost.InDragArea(620, 800, () => false) && !TitleBarHost.InDragArea(662, 800, () => true), "the gap beside the buttons always moves the window, the buttons never");

        TitleBarHost.Handle((IntPtr)(0x100 + 3), unchecked((IntPtr)(int)0x80102030), out _);
        var set = TitleBarHost.Colors(false, false, false, true, true).back;
        TitleBarHost.Handle((IntPtr)(0x200 + 3), IntPtr.Zero, out _);
        Check(set is { A: 0x80, R: 0x10, G: 0x20, B: 0x30 } && TitleBarHost.Colors(false, false, false, true, true).back is { A: 255, R: 255 },
            $"the application's button colour is used and dropped: {set}");
        Check(TitleBarHost.Handle((IntPtr)1, IntPtr.Zero, out var host) && host != IntPtr.Zero && !TitleBarHost.Handle((IntPtr)2, IntPtr.Zero, out _),
            "answers as the host and leaves Wine's own messages alone");

        var overlay = TitleBarHost.Build();
        overlay.Measure(new Windows.Foundation.Size(400, 300));
        overlay.Arrange(new Windows.Foundation.Rect(0, 0, 400, 300));
        var buttons = (overlay.Children[0] as Microsoft.UI.Xaml.Controls.StackPanel)!;
        Check(buttons.ActualWidth == 138 && buttons.ActualHeight == 32 && overlay.Background == null, $"three buttons of 46x32: {buttons.ActualWidth}x{buttons.ActualHeight}");

        var popup = new Microsoft.UI.Xaml.Controls.Primitives.Popup { Child = new Microsoft.UI.Xaml.Controls.Border() };
        var tip = new Microsoft.UI.Xaml.Controls.Primitives.Popup { Child = new Microsoft.UI.Xaml.Controls.ToolTip() };
        Check(!TitleBarHost.TooltipOpen(new[] { popup }) && TitleBarHost.TooltipOpen(new[] { popup, tip }), "only a tooltip is drawn over the caption buttons");
        Check(TitleBarHost.Handle((IntPtr)5, IntPtr.Zero, out _) && TitleBarHost.Handle((IntPtr)5, (IntPtr)1, out _), "hides and shows the buttons for full screen mode");
    }

    /* AcrylicBrush from code: the values reach Uno's brush and read back */
    static void AcrylicBrushes()
    {
        var brush = new UI_Xaml_Media_AcrylicBrush { UnoObject = new Mux.Media.AcrylicBrush() };
        var abi = (IUI_Xaml_Media_IAcrylicBrush_Abi)brush;
        int source = -1;
        double opacity = 0;
        long duration = 0;
        /* a new brush, as Windows 10 has it */
        UI_Color tint, fallback;
        int d = abi.get_TintColor(&tint) | abi.get_TintOpacity(&opacity) | ((IUI_Xaml_Media_IXamlCompositionBrushBase_Abi)brush).get_FallbackColor(&fallback);
        Check(d == 0 && opacity == 1 && (tint.A, tint.R, tint.G, tint.B) == (0xcc, 0xff, 0xff, 0xff) && (fallback.A, fallback.R, fallback.G, fallback.B) == (0, 0xff, 0xff, 0xff),
              $"a new AcrylicBrush: opacity {opacity}, tint {tint.A:x2}{tint.R:x2}{tint.G:x2}{tint.B:x2}, fallback {fallback.A:x2}{fallback.R:x2}{fallback.G:x2}{fallback.B:x2}, {d:x}");
        int r = abi.put_BackgroundSource((int)1 /* Backdrop */) | abi.put_TintOpacity(0.25) | abi.get_BackgroundSource(&source) | abi.get_TintOpacity(&opacity) |
                abi.get_TintTransitionDuration(&duration) | abi.put_TintTransitionDuration(0);
        var uno = brush.UnoObject as Mux.Media.AcrylicBrush;
        Check(r == 0 && source == 1 && opacity == 0.25 && duration == TimeSpan.FromMilliseconds(500).Ticks && uno is { TintOpacity: 0.25 } &&
              uno.BackgroundSource.ToString() == "Backdrop",
              $"AcrylicBrush from code: source {source}, opacity {opacity}, transition {duration}, {r:x}, Uno's {uno?.BackgroundSource} {uno?.TintOpacity}");
        /* set through the property object, read through the getter, and the other way round */
        var property = Mux.Media.AcrylicBrush.TintTransitionDurationProperty;
        uno!.SetValue(property, TimeSpan.FromMilliseconds(80));
        abi.get_TintTransitionDuration(&duration);
        abi.put_TintTransitionDuration(TimeSpan.FromMilliseconds(120).Ticks);
        Check(duration == TimeSpan.FromMilliseconds(80).Ticks && uno.GetValue(property) is TimeSpan { TotalMilliseconds: 120 },
              $"AcrylicBrush.TintTransitionDuration: the property and its object agree: {duration}, {uno.GetValue(property)}");
    }

    /* the fallback colour: asked for, and over the desktop in an inactive window; not over the page */
    static void AcrylicFallback()
    {
        static bool Solid(Mux.Media.AcrylicBrush b)
        {
            if (b.GetValue(Mux.Media.XamlCompositionBrushBase.CompositionBrushProperty) == null) b.OnConnectedInternal();   /* as its first use does */
            return b.GetValue(Mux.Media.XamlCompositionBrushBase.CompositionBrushProperty) is Microsoft.UI.Composition.CompositionColorBrush;
        }
        var page = new Mux.Media.AcrylicBrush { BackgroundSource = Mux.Media.AcrylicBackgroundSource.Backdrop };
        var host = new Mux.Media.AcrylicBrush { BackgroundSource = Mux.Media.AcrylicBackgroundSource.HostBackdrop };
        var seen = $"{Solid(page)} {Solid(host)}";
        Mux.Media.AcrylicBrush.OnWindowActivationChanged(false);
        seen += $", inactive {Solid(page)} {Solid(host)}";
        Mux.Media.AcrylicBrush.OnWindowActivationChanged(true);
        page.AlwaysUseFallback = true;
        seen += $", active and asked for {Solid(page)} {Solid(host)}";
        Check(seen == "False False, inactive False True, active and asked for True False", $"AcrylicBrush shows its fallback colour (page, desktop): {seen}");
    }

    /* IVector.GetView, and VisualTreeHelper's lists of open popups: IVectorView of a runtime class */
    static void VectorViews()
    {
        var panel = new Mux.Controls.StackPanel();
        panel.Children.Add(new Mux.Controls.Border());
        var last = new Mux.Controls.Border();
        panel.Children.Add(last);
        var vector = new VectorShim(new AbiList<Mux.UIElement>(panel.Children), true, "test");
        var iid = PInterface.Iid($"pinterface({{913337e9-11a1-4345-a3a2-4e7f956e222d}};rc(Windows.UI.Xaml.UIElement;{PInterface.Sig(Iids.UI_Xaml_IUIElement)}))");
        IntPtr p = Ccw.Get(vector, iid), view = IntPtr.Zero, item = IntPtr.Zero;
        int got = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)p)[8])(p, &view);
        uint size = 0, index = 9;
        byte found = 0;
        int behind = 0;
        if (got == 0)
        {
            var v = *(IntPtr**)view;
            got = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)v[7])(view, &size) | ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)v[6])(view, 1, &item) |
                  ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, byte*, int>)v[8])(view, item, &index, &found);
            IntPtr none = IntPtr.Zero;
            behind = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)v[6])(view, 2, &none);
        }
        Check(got == 0 && size == 2 && Shim.UnoOf(item) == last && found == 1 && index == 1 && behind == unchecked((int)0x8000000B), $"IVector.GetView: {got:x}, {size} items, the last at {index}, behind the end {behind:x}");
        if (item != IntPtr.Zero) Ccw.ComRelease(item);
        if (view != IntPtr.Zero) Ccw.ComRelease(view);
        Ccw.ComRelease(p);
    }

    /* a DateTime before 1601, such as the default of an application's own property, there and back */
    static void EarlyDates()
    {
        foreach (var date in new[] { default, new DateTimeOffset(1500, 2, 3, 4, 5, 6, TimeSpan.Zero), DateTimeOffset.MaxValue, new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.FromHours(2)) })
        {
            var p = Boxing.Box(date);
            var back = Boxing.Unbox(p);
            Ccw.ComRelease(p);
            Check(back is DateTimeOffset b && b.UtcTicks == date.UtcTicks, $"a DateTime there and back: {date:u} {back:u}");
        }
    }

    /* picture addresses relative to their file, and an application's own Brush property set by a colour's text */
    static void RelativeAddresses()
    {
        var root = System.Xml.Linq.XElement.Parse("<a><BitmapImage UriSource='../Assets/My Map.png'/><Image Source='/Assets/Logo.png'/><Image Source='Near.png'/>" +
                                                  "<Image Source='{Binding}'/><BitmapImage UriSource='ms-appx:///x.png'/><ResourceDictionary Source='Light.xaml'/></a>");
        XbfLoader.RelativePictures(root, "Pages/");
        var seen = string.Join(" ", root.Elements().Select(e => e.Attributes().First().Value));
        Check(seen == "ms-appx:///Assets/My%20Map.png ms-appx:///Assets/Logo.png ms-appx:///Pages/Near.png {Binding} ms-appx:///x.png Light.xaml", $"relative picture addresses: {seen}");
        var addresses = string.Join(" ", "/Assets/Logo.png Assets/Logo.png file:///C:/none/Logo.png ms-appx:///Assets/Logo.png https://example.com/a".Split(' ')
            .Select(a => (NativeControls.TextValue("System.Uri", a) as Uri)?.OriginalString ?? "none"));
        Check(addresses == "ms-appx:///Assets/Logo.png ms-appx:///Assets/Logo.png file:///C:/none/Logo.png ms-appx:///Assets/Logo.png https://example.com/a", $"texts as addresses: {addresses}");
        var paths = string.Join(" ", "ms-appx:///Assets/Logo.png ms-appx://store/Assets/Logo.png MS-APPX://a.b/x#Family ms-appx:/x file:///C:/x".Split(' ').Select(a => PackageUri.PathOf(a) ?? "none"));
        Check(paths == "Assets/Logo.png Assets/Logo.png x#Family none none", $"paths in the package: {paths}");
        var brush = NativeControls.TextValue("Windows.UI.Xaml.Media.Brush", "#00FFFFFF") as Mux.Media.SolidColorBrush;
        Check(brush is { Color: { A: 0, R: 255, G: 255, B: 255 } }, $"a colour's text as an application's Brush: {brush?.Color}");
        var picture = NativeControls.TextValue("Windows.UI.Xaml.Media.ImageSource", "file:///C:/none/Logo.png") as Mux.Media.Imaging.BitmapImage;
        Check(picture?.UriSource?.AbsoluteUri == "file:///C:/none/Logo.png", $"an address as an application's ImageSource: {picture?.UriSource}");
        var bar = System.Xml.Linq.XElement.Parse("<CommandBar xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><CheckBox/><AppBarButton/>" +
                                                 "<CommandBar.SecondaryCommands><AppBarSeparator/><TextBlock/></CommandBar.SecondaryCommands></CommandBar>");
        XbfLoader.ContainCommandBarContent(bar);
        var kinds = string.Join(" ", bar.Descendants().Select(e => e.Name.LocalName));
        Check(kinds == "AppBarElementContainer CheckBox AppBarButton CommandBar.SecondaryCommands AppBarSeparator AppBarElementContainer TextBlock", $"elements in a command bar: {kinds}");
        var loaded = Mux.Markup.XamlReader.Load(bar.ToString()) as Mux.Controls.CommandBar;
        Check(loaded is { PrimaryCommands.Count: 2, SecondaryCommands.Count: 2 }, $"a command bar with a check box: {loaded?.PrimaryCommands.Count} {loaded?.SecondaryCommands.Count}");
    }

    /* resources read one by one, because one entry cannot be read: a merged dictionary that is a class is not lost */
    static void MergedClassOneByOne()
    {
        var top = System.Xml.Linq.XElement.Parse("<Application xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:own='using:XamlShim.Abi'>" +
            "<ResourceDictionary><ResourceDictionary.MergedDictionaries><own:SelfTestDictionary/><ResourceDictionary><x:String x:Key='Plain'>plain</x:String></ResourceDictionary></ResourceDictionary.MergedDictionaries>" +
            "<own:NoSuchClass x:Key='Broken'/><x:String x:Key='Own'>own</x:String></ResourceDictionary></Application>");
        var built = XbfLoader.BuildDictionary(top, top.Elements().ToList(), "selftest");
        string Text(string key) => built.TryGetValue(key, out var v) ? $"{v}" : "none";
        Check(Text("OfTheClass") == "found" && Text("Plain") == "plain" && Text("Own") == "own" && Text("Broken") == "none",
              $"a merged dictionary that is a class, read one by one: {Text("OfTheClass")} {Text("Plain")} {Text("Own")} {Text("Broken")}");
    }

    /* a property that the package's WinUI 2 library registers for its class is Uno's own on Uno's object, and its own on any other */
    static unsafe void PropertyOfWinUi2Library()
    {
        IntPtr name = HString.Create("PaneTitle"), text = HString.Create("String"), owner = HString.Create("Microsoft.UI.Xaml.Controls.NavigationView"), dp;
        int hr = DependencyProperties.Register(name, new TypeName { Name = text, Kind = 0 }, new TypeName { Name = owner, Kind = 1 }, IntPtr.Zero, false, &dp);
        var view = new Mux.Controls.NavigationView();
        var other = new Mux.Controls.Button();
        IntPtr value = Boxing.Box("library"), read;
        var onView = (IUI_Xaml_IDependencyObject_Abi)Shim.For(view);
        var onOther = (IUI_Xaml_IDependencyObject_Abi)Shim.For(other);
        onView.SetValue(dp, value);
        var title = view.PaneTitle;
        view.PaneTitle = "uno";
        onView.GetValue(dp, &read);
        var back = Boxing.Unbox(read);
        onOther.SetValue(dp, value);
        var elsewhere = other.GetValue(Mux.Controls.NavigationView.PaneTitleProperty);
        onOther.GetValue(dp, &read);
        Check(hr == 0 && title == "library" && back is "uno" && Boxing.Unbox(read) is "library" && elsewhere is not "library",
              $"a property of WinUI 2's library on Uno's control: {hr:x8} {title} {back}, on another: {Boxing.Unbox(read)} {elsewhere}");
        Ccw.ComRelease(value);
        HString.Delete(name);
        HString.Delete(text);
        HString.Delete(owner);
    }

    /* a style of a WinUI 2 class keeps its setters; one of a property that nobody has goes */
    static void SettersOfWinUi2()
    {
        var root = System.Xml.Linq.XElement.Parse("<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:m='using:Microsoft.UI.Xaml.Controls'>" +
            "<Style TargetType='m:NavigationView'><Setter Property='PaneDisplayMode' Value='Top'/><Setter Property='NoSuchThing' Value='1'/></Style></ResourceDictionary>");
        XbfLoader.QualifyAttachedSetters(root);
        var left = string.Join(" ", root.Descendants().Where(e => e.Name.LocalName == "Setter").Select(e => e.Attribute("Property")!.Value));
        Check(left == "PaneDisplayMode", $"the setters of a WinUI 2 class: {left}");
    }

    /* a visual state names an element that is held back (x:Load="False"): a setter and an animation bring it into the tree */
    static void StateNamesHeldBack()
    {
        var grid = (Mux.Controls.Grid)Mux.Markup.XamlReader.Load("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='A'><VisualState x:Name='S'><VisualState.StateTriggers><StateTrigger IsActive='False'/></VisualState.StateTriggers>" +
            "<VisualState.Setters><Setter Target='HeldA.Opacity' Value='0.5'/></VisualState.Setters></VisualState></VisualStateGroup><VisualStateGroup x:Name='B'><VisualState x:Name='T'>" +
            "<VisualState.StateTriggers><StateTrigger IsActive='False'/></VisualState.StateTriggers><Storyboard><ObjectAnimationUsingKeyFrames Storyboard.TargetName='HeldB' Storyboard.TargetProperty='Visibility'>" +
            "<DiscreteObjectKeyFrame KeyTime='0' Value='Collapsed'/></ObjectAnimationUsingKeyFrames></Storyboard></VisualState></VisualStateGroup></VisualStateManager.VisualStateGroups></Grid>");
        var before = Mux.HeldBackElements.Find;
        var asked = new List<string>();
        Mux.HeldBackElements.Find = (owner, name) =>
        {
            asked.Add(name);
            var element = new Mux.Controls.Border { Name = name };
            ((Mux.Controls.Grid)owner).Children.Add(element);
            return element;
        };
        try
        {
            var none = asked.Count;
            foreach (var group in Mux.VisualStateManager.GetVisualStateGroups(grid)) ((Mux.StateTrigger)group.States[0].StateTriggers[0]).IsActive = true;
            var a = grid.FindName("HeldA") as Mux.Controls.Border;
            var b = grid.FindName("HeldB") as Mux.Controls.Border;
            Check(none == 0 && a?.Opacity == 0.5 && b != null && asked.Distinct().Count() == 2 && grid.Children.Count == 2,
                  $"a visual state names an element that is held back: asked {string.Join(" ", asked)}, {a?.Opacity}, {b?.Visibility}");
        }
        finally { Mux.HeldBackElements.Find = before; }
    }

    /* a binding to a property whose type is the application's: Uno asks for a converter to it, which gives the native object itself */
    static void ValueOfOwnType()
    {
        var pointer = Ccw.Get(UnsetValueObject.Instance);   /* any COM object */
        var native = NativeObject.For(pointer);
        Ccw.ComRelease(pointer);
        foreach (var type in new[] { NativeTypes.StandIn("Own.Application.IViewModel"), typeof(OwnTypeInMetadata) })
        {
            var property = Microsoft.UI.Xaml.DependencyProperty.RegisterAttached("ValueOf" + type.Name, type, typeof(OwnTypeInMetadata), new Microsoft.UI.Xaml.PropertyMetadata(null));
            var element = new Microsoft.UI.Xaml.Controls.Border { Tag = native };
            Microsoft.UI.Xaml.Data.BindingOperations.SetBinding(element, property, new Microsoft.UI.Xaml.Data.Binding { Source = element, Path = new Microsoft.UI.Xaml.PropertyPath("Tag") });
            var value = element.GetValue(property);
            Check(ReferenceEquals(value, native), $"a native object bound to a property of the application's type {type.Name}: {value?.GetType().Name ?? "null"}");
        }
    }
    sealed class OwnTypeInMetadata : NativeStandInObject;

    /* the shim's TabView is no TabView to the code of the WinUI 2 package, which would take it for its own object in memory; everything else it answers, and
     * other code gets all */
    static unsafe void ContainersOfThePackage()
    {
        IntPtr caller = IntPtr.Zero;
        var before = WinUi2.InPackage;
        var tabs = Boxing.BoxAs(new Mux.Controls.TabView(), Iids.UI_Xaml_IUIElement);
        try
        {
            string Ask(Guid iid)
            {
                int hr = Ccw.QueryInterface(tabs, iid, out var p);
                if (hr >= 0) Ccw.ComRelease(p);
                return $"{hr:x}";
            }
            var plain = Ask(Iids.Microsoft_UI_Xaml_Controls_ITabView);
            WinUi2.InPackage = a => { caller = a; return true; };
            var package = $"{Ask(Iids.Microsoft_UI_Xaml_Controls_ITabView)} {Ask(Iids.UI_Xaml_IUIElement)} {Ask(Ccw.IID_IInspectable)}";
            WinUi2.InPackage = a => false;
            var other = Ask(Iids.Microsoft_UI_Xaml_Controls_ITabView);
            Check(plain == "0" && package == "80004002 0 0" && other == "0" && caller != IntPtr.Zero && Ccw.IsOwnBlock(tabs),
                  $"a container asked by the WinUI 2 package: {plain}, {package}, {other}, caller {(caller == IntPtr.Zero ? "unknown" : "known")}");
        }
        finally { WinUi2.InPackage = before; Ccw.ComRelease(tabs); }

        /* the same for an application's class derived from it, asked through a block of the shim's; and an object made over the shim's Control has the
         * interface from outside, as the package's own TabView: that question goes on to it */
        foreach (var (made, wanted) in new (Mux.Controls.Control, string)[] { (new Mux.Controls.TabView(), "80004002"), (new Mux.Controls.ContentControl(), "0") })
        {
            /* an outer object that answers for everything, with itself; nothing else is called on it */
            var outer = (IntPtr*)System.Runtime.InteropServices.NativeMemory.Alloc(4 * (nuint)sizeof(IntPtr));
            outer[0] = (IntPtr)(outer + 1);
            outer[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&OuterQuery;
            outer[2] = outer[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&OuterCount;
            var (inner, _) = Ccw.Compose(Shim.For(made), (IntPtr)outer);
            Ccw.QueryInterface(inner, Iids.UI_Xaml_IUIElement, out var element);
            try
            {
                WinUi2.InPackage = _ => true;
                int hr = Ccw.QueryInterface(element, Iids.Microsoft_UI_Xaml_Controls_ITabView, out _);
                Check($"{hr:x}" == wanted, $"a class made over the shim's {made.GetType().Name}, asked by the WinUI 2 package: {hr:x}");
            }
            finally { WinUi2.InPackage = before; }
        }
    }
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static unsafe int OuterQuery(IntPtr self, Guid* iid, IntPtr* result) { *result = self; return 0; }
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    static uint OuterCount(IntPtr self) => 1;

    /* an application's object shown without a template: its own text (ICustomPropertyProvider, then IStringable), else its class name, never the
     * name of the shim's wrapper */
    static void TextOfOwnObjects()
    {
        var got = new List<string>();
        foreach (var (custom, own) in new (string?, string?)[] { ("custom", "own"), (null, "own"), (null, null), ("", "own") })
        {
            var pointer = Ccw.Get(new TextOfTest(custom, own));
            var native = Boxing.UnboxObject(pointer);
            Ccw.ComRelease(pointer);
            var text = new Microsoft.UI.Xaml.Controls.TextBlock();
            Microsoft.UI.Xaml.Data.BindingOperations.SetBinding(text, Microsoft.UI.Xaml.Controls.TextBlock.TextProperty, new Microsoft.UI.Xaml.Data.Binding { Source = native });
            got.Add($"{native}/{text.Text}");
        }
        Check(string.Join(" ", got) == "custom/custom own/own Own.Contact/Own.Contact /", $"the text of an application's objects: {string.Join(" ", got)}");
    }
    sealed unsafe class TextOfTest(string? custom, string? own) : ShimObject, IUI_Xaml_Data_ICustomPropertyProvider_Abi, IFoundation_IStringable_Abi
    {
        public override string RuntimeClassName => "Own.Contact";
        internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [
            .. custom == null ? [] : new[] { (UI_Xaml_Data_ICustomPropertyProvider_Vtbl.Iid, UI_Xaml_Data_ICustomPropertyProvider_Vtbl.Vtbl, (Func<object, bool>)UI_Xaml_Data_ICustomPropertyProvider_Vtbl.Implements) },
            .. own == null ? [] : new[] { (Foundation_IStringable_Vtbl.Iid, Foundation_IStringable_Vtbl.Vtbl, (Func<object, bool>)Foundation_IStringable_Vtbl.Implements) },
        ];
        int IUI_Xaml_Data_ICustomPropertyProvider_Abi.GetStringRepresentation(IntPtr* result) { *result = HString.Create(custom!); return 0; }
        int IFoundation_IStringable_Abi.ToString(IntPtr* result) { *result = HString.Create(own!); return 0; }
    }

    /* a dictionary with a class of its own whose control template has compiled bindings: the elements reach the application's connector and the bindings
     * of the control the template is applied to */
    static void BindingsOfADictionary()
    {
        var top = System.Xml.Linq.XElement.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Own.Templates">
              <ControlTemplate x:Key="T" x:ConnectionId="2" TargetType="ContentControl"><TextBlock x:Name="Words" x:ConnectionId="3"/></ControlTemplate>
              <ControlTemplate x:Key="Plain" TargetType="ContentControl"><TextBlock/></ControlTemplate>
            </ResourceDictionary>
            """);
        var application = new ConnectorOfTest();
        var marked = XbfLoader.MarkDictionary(top, "Own\\Templates.xbf");
        XamlConnection.Register("Own\\Templates.xbf", Ccw.Get(application));
        var dictionary = XbfLoader.BuildDictionary(top, top.Elements().Select(e => new System.Xml.Linq.XElement(e)).ToList(), "test");
        var control = new Microsoft.UI.Xaml.Controls.ContentControl { Template = (Microsoft.UI.Xaml.Controls.ControlTemplate)dictionary["T"] };
        control.ApplyTemplate();
        Check(marked && string.Join(" ", application.Heard) == "component 3 TextBlock bindings for 2 ContentControl bindings 3 TextBlock",
              $"compiled bindings in the template of a dictionary: {string.Join(" ", application.Heard)}");
    }
    /* what an application's metadata is not asked for: to make a value that cannot be made without its text (an enumeration), and the base type of the
     * root; it answers both with an exception */
    static void QuestionsToMetadata()
    {
        var asked = new List<string>();
        NativeControls.Construct(new OwnTypeInMetadata(), "Own.Colour", Ccw.Get(new XamlTypeOfTest("Own.Colour", asked), Iids.UI_Xaml_Markup_IXamlType));
        var plain = Ccw.Get(new XamlTypeOfTest("Own.Model", asked, "Object"), Iids.UI_Xaml_Markup_IXamlType);
        var found = NativeControls.WindowsBase(plain);
        var button = Ccw.Get(new XamlTypeOfTest("Own.Button", asked, "Windows.UI.Xaml.Controls.Button"), Iids.UI_Xaml_Markup_IXamlType);
        var framework = NativeControls.WindowsBase(button);
        Ccw.ComRelease(plain);
        Ccw.ComRelease(button);
        Check(string.Join(" ", asked) == "base:Own.Model base:Own.Button" && found == null && framework == "Windows.UI.Xaml.Controls.Button",
              $"questions to an application's metadata: {string.Join(" ", asked)}, bases {found ?? "none"} and {framework ?? "none"}");
    }
    sealed unsafe class XamlTypeOfTest(string name, List<string> asked, string? parent = null) : ShimObject, IUI_Xaml_Markup_IXamlType_Abi
    {
        internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
            [(UI_Xaml_Markup_IXamlType_Vtbl.Iid, UI_Xaml_Markup_IXamlType_Vtbl.Vtbl, UI_Xaml_Markup_IXamlType_Vtbl.Implements)];
        int IUI_Xaml_Markup_IXamlType_Abi.get_FullName(IntPtr* result) { *result = HString.Create(name); return 0; }
        int IUI_Xaml_Markup_IXamlType_Abi.get_IsConstructible(byte* result) { *result = 0; return 0; }
        int IUI_Xaml_Markup_IXamlType_Abi.ActivateInstance(IntPtr* result) { asked.Add("make:" + name); *result = IntPtr.Zero; return unchecked((int)0x80004001); }
        int IUI_Xaml_Markup_IXamlType_Abi.get_BaseType(IntPtr* result)
        {
            asked.Add("base:" + name);
            *result = parent == null ? IntPtr.Zero : Ccw.Get(new XamlTypeOfTest(parent, asked), Iids.UI_Xaml_Markup_IXamlType);
            return parent == null ? unchecked((int)0x80004001) : 0;
        }
    }

    /* a page whose file has no content element: its code sets the content later, but its attributes, resources and bindings are there */
    static void PageWithoutContent()
    {
        var top = System.Xml.Linq.XElement.Parse("""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Own.Slot" x:ConnectionId="1" IsTabStop="False">
              <UserControl.Resources><SolidColorBrush x:Key="Ink" Color="#FF102030"/></UserControl.Resources>
            </UserControl>
            """);
        var application = new ConnectorOfTest();
        var control = new Microsoft.UI.Xaml.Controls.UserControl();
        var component = Ccw.Get(application);
        int hr = XbfLoader.LoadRoot(top, Shim.For(control), component, "Own\\Slot.xbf", "Own/Slot.xaml");
        Ccw.ComRelease(component);
        Check(hr == 0 && !control.IsTabStop && control.Resources.ContainsKey("Ink") && control.Content == null && string.Join(", ", application.Heard) == "bindings for 1 NativeObject, component 1 NativeObject, bindings 1 NativeObject",
              $"a page without content elements: {hr:x8}, tab stop {control.IsTabStop}, {control.Resources.Count} resources, heard {string.Join(", ", application.Heard)}");
    }

    /* Lerp, &&, || and ! in what Uno's parser knows; a text without them stays as it is */
    static void ExpressionTexts()
    {
        foreach (var (given, wanted) in new[]
        {
            ("a.X + 1", "a.X + 1"),
            ("Lerp(a.X, b, Abs(c.D))", "((a.X) + ((b) - (a.X)) * (Abs(c.D)))"),
            ("a.X > 0 && a.Y > 0 ? a : b", "((a.X > 0 ? a.Y > 0 : False) ? a : b)"),
            ("a || !b ? 1 : 0.5", "((a ? True : (b ? False : True)) ? 1 : 0.5)"),
            ("Vector3(Lerp(0, 1, t), -x, .5f).X", "(((0) + ((1) - (0)) * (t)))"),
            ("a && (b", "a && (b"),
            /* a member of what stands in parentheses */
            ("((a.Offset + b.Translation).X + 1) - 77", "((a.Offset.X + b.Translation.X) + 1) - 77"),
            ("round(clamp(((a.Offset + b.Offset).Y + -20),min(8,(a.Size.Y - 8)),9))", "round(clamp(((a.Offset.Y + b.Offset.Y) + -20), min(8, (a.Size.Y - 8)), 9))"),
            ("(-(a.Offset - Vector3(1, p.T, 3)) * 2 * a.Scale).y", "(-(a.Offset.y - (p.T)) * 2 * a.Scale.y)"),
            ("(a > 1 ? a.Offset : b.Offset).X", "((a > 1 ? a.Offset.X : b.Offset.X))"),
            ("(a + b.Offset).X", "(a.X + b.Offset.X)"),
            ("(a * b.Offset).X", "(a * b.Offset).X"),       /* a number or a vector: it is not known */
            ("(a.X + 1).X", "(a.X + 1).X"),
        })
            Check(Expressions.ForUno(given) == wanted, $"expression {given}: {Expressions.ForUno(given)}");
        var compositor = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        var set = compositor.CreatePropertySet();
        set.InsertScalar("T", 0.25f);
        set.InsertScalar("Y", 0);
        set.InsertBoolean("On", false);
        var places = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid());
        places.Offset = new(3, 4, 5);
        places.Size = new(20, 10);
        foreach (var (text, value) in new[] { ("((v.Offset + v.Offset).Y + 1) - 2", 7f), ("round(clamp((v.Offset * 2).X, 0, (v.Size + v.Size).Y))", 6f), ("Lerp(10, 20, p.T)", 12.5f), ("p.T > 0 && p.T < 1 ? 3 : 4", 3f), ("p.On || !p.On ? 5 : 6", 5f) })
        {
            var animation = compositor.CreateExpressionAnimation(Expressions.ForUno(text));
            animation.SetReferenceParameter("p", set);
            animation.SetReferenceParameter("v", places);
            set.StartAnimation("Y", animation);
            set.TryGetScalar("Y", out var found);
            Check(found == value, $"expression {text} is {found}");
        }
    }

    /* the place that the layout gives an element is in the Offset of its visual, for a formula, and follows it; what the application sets is added */
    static void PlacesOfElements()
    {
        var inner = new Mux.Controls.Border { Width = 10, Height = 10, Margin = new(30, 40, 0, 0), HorizontalAlignment = Mux.HorizontalAlignment.Left, VerticalAlignment = Mux.VerticalAlignment.Top };
        var outer = new Mux.Controls.Grid { Width = 200, Height = 200, Children = { inner } };
        void Layout() { outer.Measure(new(200, 200)); outer.Arrange(new(0, 0, 200, 200)); outer.UpdateLayout(); }
        Layout();
        var visual = Mux.Hosting.ElementCompositionPreview.GetElementVisual(inner);
        ElementPlaces.Remember(visual, inner);
        visual.Offset = new(1, 2, 0);
        var set = visual.Compositor.CreatePropertySet();
        set.InsertScalar("At", 0);
        const string text = "(v.Offset + v.Offset).X + v.offset.Y";
        var animation = visual.Compositor.CreateExpressionAnimation(Expressions.ForUno(text));
        Expressions.Remember(animation, text);
        ElementPlaces.Refer(animation, "v", visual);
        set.StartAnimation("At", animation);
        set.TryGetScalar("At", out var first);
        Check(first == 2 * 31 + 42, $"the place of an element in a formula, {animation.Expression}: {first}");
    }

    /* this.Target: the formula follows a value of the object it runs on, also through another formula of it; one that reads its own property ends */
    static void FormulasOfTheTarget()
    {
        var compositor = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        var set = compositor.CreatePropertySet();
        foreach (var name in new[] { "Place", "Lerp", "Width", "Count" }) set.InsertScalar(name, 1);
        void Start(string property, string text)
        {
            var animation = compositor.CreateExpressionAnimation(text);
            using (OwnTarget.Name(animation, set, property)) set.StartAnimation(property, animation);
            Check(animation.Expression == text, $"the formula of {property} is as it was given: {animation.Expression}");
        }
        Start("Lerp", "This.Target.Place / 10");
        Start("Width", "100 - 50 * this.Target.Lerp");
        Start("Count", "this.Target.Count + 1");
        set.InsertScalar("Place", 10);
        set.TryGetScalar("Lerp", out var lerp);
        set.TryGetScalar("Width", out var width);
        set.TryGetScalar("Count", out var count);
        Check(lerp == 1 && width == 50 && count == 2, $"formulas of the object they run on: {lerp}, {width}, {count}");
    }

    /* a plain object of the application that names a number of its own dictionary */
    static void ResourcesOfPlainObjects()
    {
        var dictionary = System.Xml.Linq.XElement.Parse(
            "<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:my='using:Own'>" +
            "<x:Double x:Key='Wide'>1008</x:Double><x:Double x:Key='Two'>1</x:Double><x:Double x:Key='Two'>2</x:Double>" +
            "<my:Step Min='{StaticResource Wide}' Max='{StaticResource Two}' Other='{StaticResource Brush}'/><my:Panel Min='{StaticResource Wide}'/></ResourceDictionary>");
        NativeControls.PlainObjectResources(dictionary, type => type == "Own.Step");
        var step = dictionary.Elements().Single(e => e.Name.LocalName == "Step");
        var panel = dictionary.Elements().Single(e => e.Name.LocalName == "Panel");
        Check((string?)step.Attribute("Min") == "1008" && (string?)step.Attribute("Max") == "{StaticResource Two}" && (string?)step.Attribute("Other") == "{StaticResource Brush}" &&
              (string?)panel.Attribute("Min") == "{StaticResource Wide}", $"a number of the same dictionary for a plain object: {step}");
    }

    /* a rounded rectangle whose size follows a value: Uno has no animation of it */
    static void AnimatedClipSize()
    {
        var compositor = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        var set = compositor.CreatePropertySet();
        set.InsertScalar("W", 40);
        var shape = compositor.CreateRoundedRectangleGeometry();
        var animation = compositor.CreateExpressionAnimation("Vector2(p.W, 10)");
        animation.SetReferenceParameter("p", set);
        var started = AnimatedProperties.Start(shape, "Size", animation);
        var first = shape.Size;
        set.InsertScalar("W", 60);
        var second = shape.Size;
        AnimatedProperties.Stop(shape, "Size");
        set.InsertScalar("W", 80);
        Check(started && first == new System.Numerics.Vector2(40, 10) && second == new System.Numerics.Vector2(60, 10) && shape.Size == second,
              $"a clip's size follows its expression until it is stopped: {first}, {second}, {shape.Size}");

        /* the values back, the state of one that is not there (2) and of one of another type (1) */
        set.InsertColor("C", Windows.UI.Color.FromArgb(1, 2, 3, 4));
        set.InsertBoolean("On", true);
        var asked = (IUI_Composition_ICompositionPropertySet_Abi)Shim.For(set);
        unsafe
        {
            float number; UI_Color color; byte on; int s1, s2, s3, s4, s5;
            var keys = new[] { HString.Create("W"), HString.Create("C"), HString.Create("On"), HString.Create("None") };
            asked.TryGetScalar(keys[0], &number, &s1);
            asked.TryGetColor(keys[1], &color, &s2);
            ((IUI_Composition_ICompositionPropertySet2_Abi)Shim.For(set)).TryGetBoolean(keys[2], &on, &s3);
            float none; System.Numerics.Vector2 other2;
            asked.TryGetScalar(keys[3], &none, &s4);
            asked.TryGetVector2(keys[0], &other2, &s5);
            Check(number == 80 && color is { A: 1, R: 2, G: 3, B: 4 } && on == 1 && (s1, s2, s3, s4, s5) == (0, 0, 0, 2, 1), $"values of a property set: {number}, {color.R}, {on}, states {s1} {s2} {s3} {s4} {s5}");
            foreach (var k in keys) HString.Delete(k);
        }

        /* every kind of object can be referred to, also one with properties that Uno cannot even read */
        var refused = new List<string>();
        foreach (var o in new Muc.CompositionObject[] { compositor.CreateSpriteVisual(), compositor.CreateShapeVisual(), compositor.CreateSpriteShape(), compositor.CreateInsetClip(), compositor.CreateColorBrush(),
                 compositor.CreateEllipseGeometry(), compositor.CreateRectangleGeometry(), compositor.CreateLinearGradientBrush(), compositor.CreateColorGradientStop(), set, shape })
            try { AnimatedProperties.Show(o); } catch (Exception e) { refused.Add(o.GetType().Name + ": " + (e.InnerException ?? e).Message); }
        Check(refused.Count == 0, $"objects that an expression can refer to: {string.Join("; ", refused)}");

        /* as an application does it: a part of the offset from the shape's own size, which it then writes; and a value of the set that both follow. Uno dropped the
         * first error, and InsertScalar or put_Size failed (the Store's banner: its measure ended there, and the items were arranged at NaN) */
        var other = compositor.CreateRoundedRectangleGeometry();
        var face = (IUI_Composition_ICompositionRoundedRectangleGeometry_Abi)Shim.For(other);
        var half = compositor.CreateExpressionAnimation("shape.Size.X / 2 + p.W");
        var shim = Ccw.GetDefault(Shim.For(other));
        var values = Ccw.GetDefault(Shim.For(set));
        var native = Ccw.GetDefault(Shim.For(half));
        int hr = 0;
        void Do(int result) { if (hr >= 0) hr = result; }
        var names = new[] { HString.Create("shape"), HString.Create("p"), HString.Create("Offset.X"), HString.Create("W") };
        Do(((IUI_Composition_ICompositionAnimation_Abi)Shim.For(half)).SetReferenceParameter(names[0], shim));
        Do(((IUI_Composition_ICompositionAnimation_Abi)Shim.For(half)).SetReferenceParameter(names[1], values));
        Do(((IUI_Composition_ICompositionObject_Abi)Shim.For(other)).StartAnimation(names[2], native));
        string after = $"{other.Offset}";
        string error = "";
        try
        {
            Do(face.put_Size(new() { X = 100, Y = 20 }));
            after += $", {other.Offset}";
            Do(((IUI_Composition_ICompositionPropertySet_Abi)Shim.For(set)).InsertScalar(names[3], 5));
            after += $", {other.Offset}";
        }
        catch (Exception e) { error = (e.InnerException ?? e).Message; }
        Check(hr == 0 && error == "" && after == "<80, 0>, <130, 0>, <55, 0>" && other.Size.X == 100,
              $"an offset that follows the shape's own size and another value: {hr:x8} {error} {after}");
        foreach (var n in names) HString.Delete(n);
        foreach (var p in new[] { shim, values, native }) Ccw.ComRelease(p);
    }

    /* dates and times are ticks for an application: of a picker, through the ABI and back */
    static unsafe void DatesAndTimes()
    {
        var picker = new Mux.Controls.DatePicker();
        var date = (IUI_Xaml_Controls_IDatePicker_Abi)Shim.For(picker);
        var clock = new Mux.Controls.TimePicker();
        var time = (IUI_Xaml_Controls_ITimePicker_Abi)Shim.For(clock);
        long day, moment;
        /* 1 March 2026, 12:00 UTC, in 100 ns since 1601 */
        const long noon = 134168400000000000;
        int hr = date.put_Date(noon) | date.get_Date(&day) | time.put_Time(TimeSpan.FromMinutes(95).Ticks) | time.get_Time(&moment);
        Check(hr == 0 && day == noon && picker.Date.UtcDateTime == new DateTime(2026, 3, 1, 12, 0, 0) && moment == 57_000_000_000 && clock.Time == new TimeSpan(1, 35, 0),
              $"dates and times: {hr:x8}, {picker.Date.UtcDateTime:u} {day - noon}, {clock.Time} {moment}");
    }

    /* an application's description of an effect: a name, a number called Opacity, and another effect as its source */
    sealed unsafe class EffectOfTest(string name, float opacity, EffectOfTest? source) : ShimObject
    {
        static readonly IntPtr interop = Interop(), effect = Effect();
        public override string RuntimeClassName => "Own.Effect";
        internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
            [(new("cb51c0ce-8fe6-4636-b202-861faa07d8f3"), effect, _ => true), (new("2fc57384-a068-44d7-a331-30982fcf7177"), interop, _ => true)];
        static EffectOfTest Self(IntPtr b) => (EffectOfTest)Ccw.Target(b);
        static IntPtr Interop()
        {
            var v = (IntPtr*)System.Runtime.CompilerServices.RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(EffectOfTest), sizeof(IntPtr) * 9);
            var unknown = stackalloc IntPtr[6];
            Ccw.FillInspectable(unknown);
            (v[0], v[1], v[2]) = (unknown[0], unknown[1], unknown[2]);
            v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)&Id;
            v[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, char*, uint*, int*, int>)&Mapping;
            v[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&One;
            v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)&Value;
            v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)&Source;
            v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&Sources;
            return (IntPtr)v;
        }
        static IntPtr Effect()
        {
            var v = (IntPtr*)System.Runtime.CompilerServices.RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(EffectOfTest), sizeof(IntPtr) * 8);
            Ccw.FillInspectable(v);
            v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&Name;
            v[7] = IntPtr.Zero;
            return (IntPtr)v;
        }
        [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        static int Name(IntPtr b, IntPtr* result) { *result = HString.Create(Self(b).Called); return 0; }
        [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        static int Id(IntPtr b, Guid* id) { *id = new("811d79a4-de28-4454-8094-c64685f8bd4c"); return 0; }
        [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        static int Mapping(IntPtr b, char* n, uint* index, int* kind) { *index = 0; *kind = 1; return new string(n) == "Opacity" ? 0 : unchecked((int)0x80070057); }
        [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        static int One(IntPtr b, uint* count) { *count = 1; return 0; }
        [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        static int Value(IntPtr b, uint index, IntPtr* result)
        {
            var boxed = Boxing.Box(Self(b).Opacity);
            int hr = Ccw.QueryInterface(boxed, Iids.Foundation_IPropertyValue, out *result);
            Ccw.ComRelease(boxed);
            return hr;
        }
        [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        static int Source(IntPtr b, uint index, IntPtr* result) { *result = Self(b).Under is { } s ? Ccw.Get(s) : IntPtr.Zero; return 0; }
        [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        static int Sources(IntPtr b, uint* count) { *count = Self(b).Under == null ? 0u : 1u; return 0; }
        string Called => name;
        float Opacity => opacity;
        EffectOfTest? Under => source;
    }

    /* the values of an effect belong to each brush: written into its Properties, or animated, by the name of an effect inside the graph */
    static unsafe void ValuesOfAnEffect()
    {
        var c = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        IntPtr compositor = Ccw.Get(Shim.For(c), Iids.UI_Composition_ICompositor), described = Ccw.Get(new EffectOfTest("Outer", 1, new EffectOfTest("Fade", 0.75f, null))), factory = IntPtr.Zero, one = IntPtr.Zero, two = IntPtr.Zero, properties = IntPtr.Zero;
        int hr = UI_Composition_ICompositor_Call.CreateEffectFactory(compositor, described, &factory);
        if (hr >= 0) hr = UI_Composition_ICompositionEffectFactory_Call.CreateBrush(factory, &one);
        if (hr >= 0) hr = UI_Composition_ICompositionEffectFactory_Call.CreateBrush(factory, &two);
        Check(hr == 0 && Shim.UnoOf(one) is Muc.CompositionEffectBrush && Shim.UnoOf(two) is Muc.CompositionEffectBrush, $"two brushes of an application's effect: {hr:x8}");
        if (hr < 0 || Shim.UnoOf(one) is not Muc.CompositionEffectBrush first || Shim.UnoOf(two) is not Muc.CompositionEffectBrush second) return;
        var names = new[] { HString.Create("Fade.Opacity"), HString.Create("Nobody.Opacity"), HString.Create("Outer.Colour") };
        ((IUI_Composition_ICompositionObject_Abi)Shim.For(first)).get_Properties(&properties);
        foreach (var n in names) if (hr >= 0) hr = UI_Composition_ICompositionPropertySet_Call.InsertScalar(properties, n, 0.25f);
        string written = $"{EffectValues.Read(first, "Fade.Opacity")} {EffectValues.Read(second, "Fade.Opacity")} {EffectValues.Read(first, "Outer.Opacity")}";
        Check(hr == 0 && written == "0.25 0.75 1", $"an effect's value in one brush, in the other, and of another effect: {hr:x8} {written}");
        var animation = c.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, 0.5f);
        animation.Duration = TimeSpan.FromMilliseconds(1);
        var native = Ccw.Get(Shim.For(animation), Iids.UI_Composition_ICompositionAnimation);
        hr = ((IUI_Composition_ICompositionObject_Abi)Shim.For(second)).StartAnimation(names[0], native);
        int running = animation.Started();
        /* its frames come from the thread's queue, which a self-test has none of; its time begins with the first */
        for (int i = 0; i < 100 && animation.Started() > 0; i++) { animation.Frame(); Thread.Sleep(2); }
        Check(hr == 0 && running == 1 && animation.Started() == 0 && EffectValues.Read(second, "Fade.Opacity") is 0.5f && EffectValues.Read(first, "Fade.Opacity") is 0.25f,
              $"an effect's value animated: {hr:x8}, on {running}, then {EffectValues.Read(second, "Fade.Opacity")}, still running {animation.Started()}");
        foreach (var n in names) HString.Delete(n);
        foreach (var x in new[] { native, properties, one, two, factory, described, compositor }) if (x != IntPtr.Zero) Ccw.ComRelease(x);
    }

    /* the scroll position for expressions: one set for a viewer, with a vector that starts at 0 */
    static unsafe void ScrollPositionOfAViewer()
    {
        var viewer = new Mux.Controls.ScrollViewer { Content = new Mux.Controls.Grid { Height = 900 } };
        var given = Ccw.Get(Shim.For(viewer));
        var grid = Ccw.Get(Shim.For(new Mux.Controls.Grid()));
        var preview = (IUI_Xaml_Hosting_IElementCompositionPreviewStatics_Abi)new UI_Xaml_Hosting_ElementCompositionPreview_Factory();
        IntPtr first, second, none;
        int hr = preview.GetScrollViewerManipulationPropertySet(given, &first), again = preview.GetScrollViewerManipulationPropertySet(given, &second), wrong = preview.GetScrollViewerManipulationPropertySet(grid, &none);
        var state = ((Muc.CompositionPropertySet)Boxing.Unbox(first)!).TryGetVector3("Translation", out var translation);
        Check(hr == 0 && again == 0 && first == second && state == Muc.CompositionGetValueStatus.Succeeded && translation == default && wrong == unchecked((int)0x80070057) && none == IntPtr.Zero,
              $"a scroll viewer's position: {hr:x8}, the same set {first == second}, {state} {translation}, for a grid {wrong:x8}");
        foreach (var p in new[] { given, grid, first, second }) Ccw.ComRelease(p);
    }

    /* points and numbers through the ABI, in the order an application uses: append, read, find, replace, a view, an iterator, past the end */
    static unsafe void ListsOfValues()
    {
        static int Slot(IntPtr p, int slot, uint index, void* item) => ((delegate* unmanaged[Stdcall]<IntPtr, uint, void*, int>)(*(IntPtr**)p)[slot])(p, index, item);
        var line = new Mux.Shapes.Polyline();
        IntPtr points, view, iterator;
        ((IUI_Xaml_Shapes_IPolyline_Abi)Shim.For(line)).get_Points(&points);
        var table = *(IntPtr**)points;
        ((delegate* unmanaged[Stdcall]<IntPtr, Foundation_Point, int>)table[13])(points, new() { X = 1.5f, Y = 2 });
        ((delegate* unmanaged[Stdcall]<IntPtr, Foundation_Point, int>)table[13])(points, new() { X = 3, Y = 4 });
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, Foundation_Point, int>)table[11])(points, 1, new() { X = 9, Y = 8 });
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, Foundation_Point, int>)table[10])(points, 0, new() { X = -1, Y = 0.25f });
        uint index = 99, count = 0;
        byte found = 0;
        ((delegate* unmanaged[Stdcall]<IntPtr, Foundation_Point, uint*, byte*, int>)table[9])(points, new() { X = 3, Y = 4 }, &index, &found);
        Foundation_Point second;
        int inside = Slot(points, 6, 1, &second), outside = Slot(points, 6, 3, &second);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)table[8])(points, &view);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)view)[7])(view, &count);
        Check(string.Join(" ", line.Points.Select(p => FormattableString.Invariant($"{p.X},{p.Y}"))) == "-1,0.25 9,8 3,4" && index == 2 && found == 1 && inside == 0 &&
              second.X == 9 && outside == unchecked((int)0x8000000B) && count == 3, $"a line's points: {line.Points.Count}, found at {index}, the second {second.X},{second.Y}, past the end {outside:x8}, a view of {count}");

        var dashes = new Mux.Media.DoubleCollection();
        var numbers = Ccw.GetDefault(Shim.For(dashes));
        table = *(IntPtr**)numbers;
        var given = stackalloc double[3] { 4, 2.5, 1 };
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, double*, int>)table[17])(numbers, 3, given);
        ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)table[13])(numbers, 7);
        ((delegate* unmanaged[Stdcall]<IntPtr, double, uint*, byte*, int>)table[9])(numbers, 2.5, &index, &found);
        Ccw.QueryInterface(numbers, PInterface.Iid("pinterface({faa585ea-6214-4217-afda-7f46de5869b3};f8)"), out var iterable);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)iterable)[6])(iterable, &iterator);
        double sum = 0, one;
        for (byte has = 1; has != 0 && ((delegate* unmanaged[Stdcall]<IntPtr, double*, int>)(*(IntPtr**)iterator)[6])(iterator, &one) == 0;
             ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)iterator)[8])(iterator, &has)) sum += one;
        Reflect.Set(Shim.For(line), "StrokeDashArray", Boxing.Unbox(numbers));
        Check(dashes.SequenceEqual([4, 2.5, 1, 7]) && index == 1 && found == 1 && sum == 14.5 && line.StrokeDashArray?.Count == 4,
              $"dashes: {string.Join(" ", dashes)}, found at {index}, sum {sum}, the line has {line.StrokeDashArray?.Count}");
        foreach (var p in new[] { points, view, numbers, iterable, iterator }) Ccw.ComRelease(p);
    }

    /* Every property of every class that can be made: the pointer it gives is the interface the metadata names, because a caller uses it as that one without
     * asking. The ones that are not are listed; a new one is a fault. */
    static unsafe void PromisedInterfaces()
    {
        int classes = 0, given = 0;
        HashSet<string> wrong = [];
        foreach (var name in ClassTable.DefaultActivatable.Order(StringComparer.Ordinal))
        {
            ShimObject? shim;
            try { shim = ShimFactory.CreateUno(name) is { } uno ? Shim.TryFor(uno) : null; }
            catch (Exception) { continue; }
            if (shim == null) continue;
            classes++;
            void Compare(IntPtr p, Guid iid, string what)
            {
                given++;
                var answers = Ccw.QueryInterface(p, iid, out var q) >= 0;
                if (!answers || *(IntPtr*)p != *(IntPtr*)q) wrong.Add($"{what} ({(answers ? "another interface" : $"not there: {Ccw.Unwrap(p)?.RuntimeClassName ?? "not ours"}")})");
                if (answers) Ccw.ComRelease(q);
                Ccw.ComRelease(p);
            }
            if (shim.GetType().GetCustomAttributes(typeof(GivesAttribute), false) is [GivesAttribute self]) Compare(Ccw.GetDefault(shim), self.Iid, name);
            foreach (var type in shim.GetType().GetInterfaces())
                foreach (var method in type.GetMethods())
                {
                    if (method.GetCustomAttributes(typeof(GivesAttribute), false) is not [GivesAttribute gives]) continue;
                    IntPtr p = IntPtr.Zero;
                    try { if ((int)method.Invoke(shim, [System.Reflection.Pointer.Box(&p, typeof(IntPtr*))])! < 0) continue; }
                    catch (Exception) { continue; }
                    if (p == IntPtr.Zero) continue;
                    Compare(p, gives.Iid, $"{type.Name[1..^4]}.{method.Name[4..]}");
                }
        }
        foreach (var w in wrong.Order(StringComparer.Ordinal)) Console.WriteLine($"     promise not kept: {w}");
        var refused = "handed out";
        try { Boxing.BoxAs(new Mux.Controls.Grid(), new Guid("5f3b7a10-6d0e-4d0b-8f0e-2f1c7a9b3d42")); }
        catch (InvalidCastException e) { refused = $"{e.HResult:x8}"; }
        Check(refused == "80004002", $"an object without the promised interface: {refused}");
        Check(classes > 100 && given > 200 && wrong.Count == 0, $"the interfaces that properties promise: {classes} classes, {given} results, {wrong.Count} properties give another");
    }

    /* Properties that promise an IVector<Object>: C++/WinRT calls its methods on the pointer it gets, without asking. Another interface of the same list has
     * a shorter table, and IndexOf (slot 9) is past its end: Terminal ended after TabView.TabItems. */
    static unsafe void ListsOfObjects()
    {
        var vector = PInterface.Iid("pinterface({913337e9-11a1-4345-a3a2-4e7f956e222d};cinterface(IInspectable))");
        void Ask(string what, delegate*<object, IntPtr*, int> get, object uno)
        {
            IntPtr given = IntPtr.Zero, asked = IntPtr.Zero;
            string found;
            try
            {
                int hr = get(Shim.For(uno), &given);
                found = hr < 0 || given == IntPtr.Zero ? $"{hr:x8} {given:x}" : Ccw.QueryInterface(given, vector, out asked) < 0 ? "no IVector<Object>"
                      : *(IntPtr*)asked == *(IntPtr*)given ? "" : "another interface";
            }
            catch (Exception e) { found = e.Message.Split('\n')[0]; }
            Check(found == "", $"{what} gives its IVector<Object>: {(found == "" ? "yes" : found)}");
            if (asked != IntPtr.Zero) Ccw.ComRelease(asked);
            if (given != IntPtr.Zero) Ccw.ComRelease(given);
        }
        static int TabItems(object s, IntPtr* r) => ((IMicrosoft_UI_Xaml_Controls_ITabView_Abi)s).get_TabItems(r);
        static int MenuItems(object s, IntPtr* r) => ((IUI_Xaml_Controls_INavigationView_Abi)s).get_MenuItems(r);
        static int RadioItems(object s, IntPtr* r) => ((IMicrosoft_UI_Xaml_Controls_IRadioButtons_Abi)s).get_Items(r);
        static int ListSelection(object s, IntPtr* r) => ((IUI_Xaml_Controls_IListViewBase_Abi)s).get_SelectedItems(r);
        var tabs = new Mux.Controls.TabView();
        Ask("TabView.TabItems", &TabItems, tabs);
        /* in a window they are the items of the list in its template */
        tabs.SetValue(Mux.Controls.TabView.TabItemsProperty, new Mux.Controls.ListView().Items);
        Ask("TabView.TabItems with its template", &TabItems, tabs);
        Ask("NavigationView.MenuItems", &MenuItems, new Mux.Controls.NavigationView());
        Ask("RadioButtons.Items", &RadioItems, new Mux.Controls.RadioButtons());
        Ask("ListView.SelectedItems", &ListSelection, new Mux.Controls.ListView());
    }

    /* The items of a list on every way to an application: as the property, as an object, and through the shim of the collection itself. The pointer that is
     * given is that of the default interface, IObservableVector<Object>, and the list's methods are behind it. */
    static unsafe void ItemsAsAnObject()
    {
        var observable = PInterface.Iid("pinterface({5917eb53-50b4-4a0d-b309-65862b3f1dbc};cinterface(IInspectable))");
        var vector = PInterface.Iid("pinterface({913337e9-11a1-4345-a3a2-4e7f956e222d};cinterface(IInspectable))");
        var list = new Mux.Controls.ListView();
        list.Items.Add("one");
        list.Items.Add("two");
        IntPtr property;
        ((IUI_Xaml_Controls_IItemsControl_Abi)Shim.For(list)).get_Items(&property);
        foreach (var (how, given) in new[] { ("property", property), ("object", Boxing.BoxObject(list.Items)), ("shim", Ccw.GetDefault(Shim.For(list.Items))) })
        {
            uint size = 0;
            var known = Ccw.QueryInterface(given, observable, out var asked) >= 0;
            var isDefault = known && *(IntPtr*)asked == *(IntPtr*)given;
            if (Ccw.QueryInterface(given, vector, out var v) >= 0)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)v)[7])(v, &size);
                Ccw.ComRelease(v);
            }
            Check(known && size == 2 && (isDefault || how == "object"), $"a list's items as {how}: observable {known}, default {isDefault}, {size} items");
            if (known) Ccw.ComRelease(asked);
            Ccw.ComRelease(given);
        }
    }

    /* a dictionary with a class of its own: the templates with a name are its fields, filled by Connect */
    static void NamedTemplatesOfADictionary()
    {
        var top = System.Xml.Linq.XElement.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Own.Layouts">
              <DataTemplate x:Key="First" x:Name="First" x:ConnectionId="2"><TextBlock/></DataTemplate>
              <DataTemplate x:Name="Second" x:ConnectionId="3"><Border/></DataTemplate>
              <DataTemplate x:Key="OnlyAKey"><Grid/></DataTemplate>
            </ResourceDictionary>
            """);
        var application = new ConnectorOfTest();
        var named = XbfLoader.NamedTemplates(top);
        XbfLoader.MarkDictionary(top, "Own\\Layouts.xbf");
        var dictionary = XbfLoader.BuildDictionary(top, top.Elements().Select(e => new System.Xml.Linq.XElement(e)).ToList(), "test");
        var component = Ccw.Get(application);
        XbfLoader.ConnectNamed(component, named, dictionary);
        Ccw.ComRelease(component);
        Check(string.Join(" ", application.Heard) == "component 2 DataTemplate component 3 DataTemplate",
              $"the named templates of a dictionary reach its class: {string.Join(" ", application.Heard)}");
    }
    sealed unsafe class ConnectorOfTest(List<string>? heard = null, string who = "component") : ShimObject, IUI_Xaml_Markup_IComponentConnector_Abi, IUI_Xaml_Markup_IComponentConnector2_Abi
    {
        public readonly List<string> Heard = heard ?? [];
        internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [
            (UI_Xaml_Markup_IComponentConnector_Vtbl.Iid, UI_Xaml_Markup_IComponentConnector_Vtbl.Vtbl, UI_Xaml_Markup_IComponentConnector_Vtbl.Implements),
            (UI_Xaml_Markup_IComponentConnector2_Vtbl.Iid, UI_Xaml_Markup_IComponentConnector2_Vtbl.Vtbl, UI_Xaml_Markup_IComponentConnector2_Vtbl.Implements),
        ];
        int IUI_Xaml_Markup_IComponentConnector_Abi.Connect(int id, IntPtr target) { Heard.Add($"{who} {id} {Boxing.UnboxObject(target)?.GetType().Name}"); return 0; }
        int IUI_Xaml_Markup_IComponentConnector2_Abi.GetBindingConnector(int id, IntPtr target, IntPtr* result)
        {
            Heard.Add($"bindings for {id} {Boxing.UnboxObject(target)?.GetType().Name}");
            *result = Ccw.Get(new ConnectorOfTest(Heard, "bindings"), Iids.UI_Xaml_Markup_IComponentConnector);
            return 0;
        }
    }

    /* an application's own slider and content control: its overrides hear of each change, also of one they make themselves, and their call to the
     * base runs Uno's method once */
    static void OverridesOfChanges()
    {
        NativeOverrides.TakeOwnBlocks = true;
        try
        {
            var heard = new List<string>();
            var slider = (Microsoft.UI.Xaml.Controls.Slider)Activator.CreateInstance(NativeControls.TestControl("Own.TestSlider", typeof(Microsoft.UI.Xaml.Controls.Slider)))!;
            NativeControls.TestNative(slider, new OverridesOfTest(slider, heard));
            var raised = new List<string>();
            slider.ValueChanged += (_, e) => raised.Add($"{e.OldValue}>{e.NewValue}");
            slider.Value = 20;
            Check(string.Join(" ", heard) == "value 0>20 value 20>25" && raised.Contains("0>20") && raised.Contains("20>25") && raised.Count == 2 && slider.Value == 25,
                  $"an own slider that corrects its value: heard {string.Join(" ", heard)}, events {string.Join(" ", raised)}, value {slider.Value}");
            heard.Clear();
            var content = (Microsoft.UI.Xaml.Controls.ContentControl)Activator.CreateInstance(NativeControls.TestControl("Own.TestContent", typeof(Microsoft.UI.Xaml.Controls.ContentControl)))!;
            NativeControls.TestNative(content, new OverridesOfTest(content, heard));
            content.Content = "0:00:05";
            content.Content = 1.5;
            content.Content = null;
            Check(string.Join(" ", heard) == "content null>0:00:05 content 0:00:05>1.5 content 1.5>null", $"an own content control hears of its content: {string.Join(" ", heard)}");
        }
        finally { NativeOverrides.TakeOwnBlocks = false; }
    }
    sealed unsafe class OverridesOfTest(object control, List<string> heard) : ShimObject, IUI_Xaml_Controls_IContentControlOverrides_Abi, IUI_Xaml_Controls_Primitives_IRangeBaseOverrides_Abi
    {
        internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces =>
        [
            (UI_Xaml_Controls_IContentControlOverrides_Vtbl.Iid, UI_Xaml_Controls_IContentControlOverrides_Vtbl.Vtbl, UI_Xaml_Controls_IContentControlOverrides_Vtbl.Implements),
            (UI_Xaml_Controls_Primitives_IRangeBaseOverrides_Vtbl.Iid, UI_Xaml_Controls_Primitives_IRangeBaseOverrides_Vtbl.Vtbl, UI_Xaml_Controls_Primitives_IRangeBaseOverrides_Vtbl.Implements),
        ];
        int IUI_Xaml_Controls_Primitives_IRangeBaseOverrides_Abi.OnValueChanged(double from, double to)
        {
            heard.Add($"value {from}>{to}");
            Base("OnValueChanged", from, to);
            if (to == 20) ((Microsoft.UI.Xaml.Controls.Slider)control).Value = 25;
            return 0;
        }
        int IUI_Xaml_Controls_IContentControlOverrides_Abi.OnContentChanged(IntPtr from, IntPtr to)
        {
            object? a = Boxing.UnboxObject(from), b = Boxing.UnboxObject(to);
            heard.Add($"content {a ?? "null"}>{b ?? "null"}");
            Base("OnContentChanged", a, b);
            return 0;
        }
        void Base(string name, params object?[] arguments) =>
            control.GetType().GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.Invoke(control, arguments);
    }

    /* the pause symbol that Windows' icon font has twice and Uno's once: both numbers are the same glyph; others stay missing */
    static void IconUnderTwoNumbers()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Uno.Fonts.Fluent", "Fonts", "uno-fluentui-assets.ttf");
        using var stream = File.OpenRead(file);
        using var loaded = FamilyListFonts.Create().LoadFontFile(stream);     /* as Uno loads the font of a package */
        var font = loaded.CreateFont(null, Microsoft.UI.Text.FontWeights.Normal, Windows.UI.Text.FontStretch.Normal, Windows.UI.Text.FontStyle.Normal, 20);
        var asked = font?.Shape("\uE62E", Uno.UI.Composition.Drawing.TextDirection.LeftToRight).Glyphs;
        var same = font?.Shape("\uF8AE", Uno.UI.Composition.Drawing.TextDirection.LeftToRight).Glyphs;
        Check(font != null && asked is [> 0] && same is [> 0] && asked[0] == same[0] && font.ContainsGlyph(0xE62E) && font.GetGlyphIndex(0xE62E) == same[0] && !font.ContainsGlyph(0xE000),
              $"the pause symbol under both of its numbers: glyphs {asked?[0]}, {same?[0]}");
    }

    /* the system's player behind Uno's element, both ways: no source and muted, nothing is to be heard */
    static unsafe void LinkToPlayer()
    {
        Check(NativePlayer.HasMembers, "Uno's session and transport controls have the members the link to a player uses");
        NativePlayer.Register();
        var presenter = new Microsoft.UI.Xaml.Controls.MediaPlayerPresenter { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
        Check(NativePicture.HasMembers && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(presenter) == 1 &&
              Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(presenter, 0) is Microsoft.UI.Xaml.Controls.Image { Source: null, Stretch: Microsoft.UI.Xaml.Media.Stretch.UniformToFill },
              "the presenter of a video has an image for its pictures, scaled as it says");
        var h = HString.Create("Windows.Media.Playback.MediaPlayer");
        IntPtr p;
        int hr = RoActivateInstance(h, &p);
        HString.Delete(h);
        if (hr < 0) { Check(true, $"no media player on this system ({hr:x8}): the link is not tested"); return; }
        var native = Boxing.UnboxObject(p)!;
        var iid = new Guid("381a83cb-6fff-499b-8d64-2885dfc1249e");
        System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(Ccw.QueryInterface(p, iid, out var player));
        Ccw.ComRelease(p);
        var v = *(IntPtr**)player;
        var putMuted = (delegate* unmanaged[Stdcall]<IntPtr, byte, int>)v[19];
        var getVolume = (delegate* unmanaged[Stdcall]<IntPtr, double*, int>)v[22];
        var putVolume = (delegate* unmanaged[Stdcall]<IntPtr, double, int>)v[23];
        putMuted(player, 1);
        putVolume(player, 0.25);
        var element = new Microsoft.UI.Xaml.Controls.MediaPlayerElement();
        var link = NativePlayer.Connect(element, native, null);
        double volume = 0;
        getVolume(player, &volume);
        Check(link != null && volume == 0.25, $"a player given to an element that is not loaded keeps its volume: {volume}");
        if (link != null)
        {
            link.Uno.Volume = 0.75;
            getVolume(player, &volume);
            Check(volume == 0.25, $"before the element is loaded Uno commands nothing: {volume}");
            link.Start();
            link.Refresh();
            Check(link.Uno.Volume == 0.25 && link.Uno.IsMuted && link.Uno.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.None,
                  $"Uno's player follows: volume {link.Uno.Volume}, muted {link.Uno.IsMuted}, {link.Uno.PlaybackSession.PlaybackState}");
            link.Uno.Volume = 0.5;
            getVolume(player, &volume);
            Check(volume == 0.5, $"Uno's controls command the player: volume {volume}");
            /* a failure has a state and a text of its own (WinUI's MediaTransportControls), which end with it */
            var controls = new Microsoft.UI.Xaml.Controls.MediaTransportControls
            {
                Template = (Microsoft.UI.Xaml.Controls.ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                    "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='MediaTransportControls'>" +
                    "<Grid x:Name='RootGrid'><VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='MediaStates'><VisualState x:Name='Normal'/><VisualState x:Name='Loading'/>" +
                    "<VisualState x:Name='Error'/><VisualState x:Name='Disabled'/></VisualStateGroup></VisualStateManager.VisualStateGroups><TextBlock x:Name='ErrorTextBlock'/></Grid></ControlTemplate>"),
            };
            element.AreTransportControlsEnabled = true;
            element.TransportControls = controls;
            controls.ApplyTemplate();
            var root = (Microsoft.UI.Xaml.FrameworkElement)Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(controls, 0);
            string State() => Microsoft.UI.Xaml.VisualStateManager.GetVisualStateGroups(root)[0].CurrentState?.Name ?? "none";
            var text = (Microsoft.UI.Xaml.Controls.TextBlock)root.FindName("ErrorTextBlock");
            link.Error = (int)Windows.Media.Playback.MediaPlayerError.SourceNotSupported;
            link.Refresh();
            Check(State() == "Error" && text.Text == "Error: Unsupported audio type or invalid file path", $"a medium that cannot be opened: {State()}, {text.Text}");
            link.Error = -1;
            link.Refresh();
            Check(State() != "Error", $"and after it: {State()}");
            NativePlayer.Connect(element, null, link);
            link.Uno.Volume = 1;
            getVolume(player, &volume);
            Check(volume == 0.5, $"a player that was taken away is left alone: volume {volume}");
        }
        Ccw.ComRelease(player);
    }
    [System.Runtime.InteropServices.DllImport("combase.dll")] static extern unsafe int RoActivateInstance(IntPtr classId, IntPtr* instance);

    /* own properties of a time and of a date, as measured on Windows (host probe dp1): zero at first, a bound value as it is */
    static void TimesOfOwnProperties()
    {
        foreach (var (name, zero, value) in new (string, object, object)[] {
                     ("Windows.Foundation.TimeSpan", TimeSpan.Zero, TimeSpan.FromSeconds(60)),
                     ("Windows.Foundation.DateTime", DateTimeOffset.FromFileTime(0), DateTimeOffset.FromFileTime(7)) })
        {
            var h = HString.Create(name);
            var type = NativeTypes.For(new TypeName { Name = h, Kind = 1 });
            HString.Delete(h);
            var property = Microsoft.UI.Xaml.DependencyProperty.RegisterAttached("Own" + type.Name, type, typeof(OwnTypeInMetadata), new Microsoft.UI.Xaml.PropertyMetadata(NativeTypes.Zero(type)));
            var element = new Microsoft.UI.Xaml.Controls.Border { Tag = value };
            var first = element.GetValue(property);
            Microsoft.UI.Xaml.Data.BindingOperations.SetBinding(element, property, new Microsoft.UI.Xaml.Data.Binding { Source = element, Path = new Microsoft.UI.Xaml.PropertyPath("Tag") });
            var bound = element.GetValue(property);
            var back = NativeObjects.ToTypeName(type);
            var text = HString.Read(back.Name);
            HString.Delete(back.Name);
            Check(Equals(first, zero) && Equals(bound, value) && text == name && back.Kind == 1, $"a property of type {name}: at first {first ?? "null"}, bound {bound ?? "null"}, its name {text}");
        }
    }

    /* two elements next to each other that are held back (Media Player's home page: the list, and the notice over it): each comes
     * back to its own place, whichever is asked for first, also when the application has put something in meanwhile */
    static void OrderOfHeldBack()
    {
        foreach (var first in new[] { "b", "c" })
        {
            var grid = new Mux.Controls.Grid();
            var all = "abcd".Select(n => new Mux.Controls.Border { Name = n.ToString() }).ToArray();
            foreach (var e in all) grid.Children.Add(e);
            DeferredLoad.TakeOut(grid, all[1]);
            DeferredLoad.TakeOut(grid, all[2]);
            grid.Children.Insert(0, new Mux.Controls.Border { Name = "x" });
            DeferredLoad.PutBack(grid, all[first == "b" ? 1 : 2]);
            DeferredLoad.PutBack(grid, all[first == "b" ? 2 : 1]);
            var names = string.Concat(grid.Children.Cast<Mux.FrameworkElement>().Select(e => e.Name));
            Check(names == "xabcd", $"held back neighbours, {first} first: {names}");
        }
    }

    /* a page's setter of an element that is taken out after the build: the state brings it back in, and sets that one */
    static void SetterOfHeldBack()
    {
        System.Xml.Linq.XNamespace shim = "using:XamlShim.Abi";
        var page = System.Xml.Linq.XElement.Parse("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='G'><VisualState x:Name='NoData'><VisualState.StateTriggers><StateTrigger IsActive='False'/></VisualState.StateTriggers>" +
            "<VisualState.Setters><Setter Target='Notice.Visibility' Value='Visible'/><Setter Target='Title.Visibility' Value='Collapsed'/></VisualState.Setters></VisualState></VisualStateGroup></VisualStateManager.VisualStateGroups>" +
            "<TextBlock x:Name='Title'/><Border x:Name='Notice' Visibility='Collapsed'/></Grid>");
        SetterTargets.Rewrite(page, shim);
        Mux.Controls.Grid grid;
        using (var setters = SetterTargets.Begin())
        {
            grid = (Mux.Controls.Grid)Mux.Markup.XamlReader.Load(page.ToString());
            setters.Join(null, null, "Page", ["Notice"]);
        }
        var notice = (Mux.Controls.Border)grid.FindName("Notice");
        grid.Children.Remove(notice);
        var before = Mux.HeldBackElements.Find;
        Mux.HeldBackElements.Find = (_, name) =>
        {
            if (name != "Notice") return null;
            grid.Children.Add(notice);
            return notice;
        };
        try
        {
            ((Mux.StateTrigger)Mux.VisualStateManager.GetVisualStateGroups(grid)[0].States[0].StateTriggers[0]).IsActive = true;
            Check(grid.Children.Contains(notice) && notice.Visibility == Mux.Visibility.Visible && ((Mux.UIElement)grid.FindName("Title")).Visibility == Mux.Visibility.Collapsed,
                  $"a page's setter of an element taken out after the build: in the page {grid.Children.Contains(notice)}, {notice.Visibility}");
        }
        finally { Mux.HeldBackElements.Find = before; }
    }

    /* an attached list of the application is written as a list of the shim's, which Uno's reader fills; anything else stays */
    static void AttachedListsOfApplication()
    {
        var page = System.Xml.Linq.XElement.Parse("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:i='using:App.Interactivity'>" +
            "<i:Interaction.Behaviors><SolidColorBrush x:Name='First' Color='Red'/><SolidColorBrush Color='Blue'/></i:Interaction.Behaviors><i:Implicit.Shows><SolidColorBrush/></i:Implicit.Shows>" +
            "<Grid.RowDefinitions><RowDefinition/></Grid.RowDefinitions><TextBlock Text='content'/></Grid>");
        AttachedLists.Rewrite(page, (type, member) => type.StartsWith("App.Interactivity.", StringComparison.Ordinal));
        string got;
        try
        {
            var grid = (Mux.Controls.Grid)Mux.Markup.XamlReader.Load(page.ToString());
            var lists = AttachedLists.GetValue(grid)?.Lists.OfType<AttachedList>().ToList() ?? [];
            got = $"{grid.Children.Count} {grid.RowDefinitions.Count} " + string.Join(" ", lists.Select(l => $"{l.Owner}.{l.Member}={l.Items.OfType<Mux.Media.SolidColorBrush>().Count()}"));
        }
        catch (Exception e) { got = e.Message + " " + page; }
        Check(got == "1 1 App.Interactivity.Interaction.Behaviors=2 App.Interactivity.Implicit.Shows=1", $"attached lists of the application: {got}");

        /* those of a page's root are read on their own; an element's inside it are not its own */
        var top = System.Xml.Linq.XElement.Parse("<Page xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:i='using:App.Interactivity'>" +
            "<Page.Resources/><i:Interaction.Behaviors><SolidColorBrush/></i:Interaction.Behaviors><Grid><i:Interaction.Behaviors><SolidColorBrush/><SolidColorBrush/></i:Interaction.Behaviors></Grid></Page>");
        var set = AttachedLists.OfRoot(top, (type, member) => type.StartsWith("App.Interactivity.", StringComparison.Ordinal));
        foreach (var ns in top.Attributes()) set?.SetAttributeValue(ns.Name, ns.Value);        /* as XbfLoader.Prepared does */
        got = set == null ? "none" : string.Join(" ", ((AttachedListSet)Mux.Markup.XamlReader.Load(set.ToString())).Lists.OfType<AttachedList>().Select(l => $"{l.Owner}.{l.Member}={l.Items.Count}"));
        Check(got == "App.Interactivity.Interaction.Behaviors=1" && top.Elements().Count() == 3, $"attached lists of a page's root: {got}");
    }

    /* a handler that another handler of the same event removes is not called any more: its delegate may be gone */
    static unsafe void HandlerRemovedWhileRaising()
    {
        var button = new Mux.Controls.Button();
        var shim = Shim.For(button);
        var iid = new Guid("de8a02b7-3f0c-4a14-9b0b-6f7c1f3f2a11");     /* the event asks for none, it only invokes */
        var calls = new List<string>();
        var tokens = new long[3];
        IntPtr Handler(string name, Action? then = null) => Ccw.Get(new NativeDelegate(iid, (_, _) => { calls.Add(name); then?.Invoke(); }), iid);
        IntPtr a = Handler("a", () => { Events.Remove(shim, "IsEnabledChanged", tokens[1]); Events.Remove(shim, "IsEnabledChanged", tokens[0]); }), b = Handler("b"), c = Handler("c");
        fixed (long* t = tokens)
        {
            Events.Add(shim, "IsEnabledChanged", a, t);
            Events.Add(shim, "IsEnabledChanged", b, t + 1);
            Events.Add(shim, "IsEnabledChanged", c, t + 2);
        }
        foreach (var h in new[] { a, b, c }) Ccw.ComRelease(h);
        button.IsEnabled = false;
        var once = string.Join(" ", calls);
        button.IsEnabled = true;
        Events.Remove(shim, "IsEnabledChanged", tokens[2]);
        button.IsEnabled = false;
        Check(once == "a c" && string.Join(" ", calls) == "a c c", $"a handler removed while the event is raised: {once}, then {string.Join(" ", calls)}");
    }

    /* UIElement.AddHandler and RemoveHandler: the handler is called with the event, and not after its removal, also when another one removes it */
    static void HandlersOfRoutedEvents()
    {
        var button = new Mux.Controls.Button();
        var shim = (UI_Xaml_UIElement)Shim.For(button);
        var e = Mux.UIElement.TappedEvent;
        var iid = Iids.UI_Xaml_Input_TappedEventHandler;
        var raise = typeof(Mux.UIElement).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).First(m => m.Name == "RaiseEvent" && m.GetParameters().Length == 3);
        void Tap() => raise.Invoke(button, new object?[] { e, new Mux.Input.TappedRoutedEventArgs(), Activator.CreateInstance(raise.GetParameters()[2].ParameterType) });
        var calls = new List<string>();
        IntPtr routed = Boxing.Box(e), a = IntPtr.Zero, b = IntPtr.Zero;
        a = Ccw.Get(new NativeDelegate(iid, (_, _) => { calls.Add("a"); shim.RemoveHandler(routed, b); }), iid);
        b = Ccw.Get(new NativeDelegate(iid, (_, _) => calls.Add("b")), iid);
        int first = shim.AddHandler(routed, a, 1), second = shim.AddHandler(routed, b, 1);
        Tap();
        var once = string.Join(" ", calls);
        shim.RemoveHandler(routed, a);
        Tap();
        Check(first == 0 && second == 0 && once == "a" && calls.Count == 1, $"AddHandler: {first:x8} {second:x8}, called {once}, then {string.Join(" ", calls)}");
        foreach (var p in new[] { routed, a, b }) Ccw.ComRelease(p);
    }

    /* SemanticZoom: its views are the lists themselves, the list knows its owner, the application sees the view that is active */
    static unsafe void SemanticZooms()
    {
        var zoom = (Mux.Controls.SemanticZoom)Mux.Markup.XamlReader.Load("<SemanticZoom xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<SemanticZoom.ZoomedInView><ListView x:Name='In'/></SemanticZoom.ZoomedInView><SemanticZoom.ZoomedOutView><GridView x:Name='Out'/></SemanticZoom.ZoomedOutView></SemanticZoom>");
        var p = Ccw.Get(Shim.For(zoom));
        IntPtr z = IntPtr.Zero, view = IntPtr.Zero, owner = IntPtr.Zero, list = Ccw.Get(Shim.For(zoom.ZoomedInView));
        byte active = 0, isIn = 0;
        int q = Ccw.QueryInterface(p, Iids.UI_Xaml_Controls_ISemanticZoom, out z), a = -1, b = -1, c = -1, d = -1;
        if (q >= 0)
        {
            a = UI_Xaml_Controls_ISemanticZoom_Call.get_IsZoomedInViewActive(z, &active);
            b = UI_Xaml_Controls_ISemanticZoom_Call.get_ZoomedInView(z, &view);
            if (view != IntPtr.Zero)
            {
                c = UI_Xaml_Controls_ISemanticZoomInformation_Call.get_IsZoomedInView(view, &isIn);
                d = UI_Xaml_Controls_ISemanticZoomInformation_Call.get_SemanticZoomOwner(view, &owner);
            }
        }
        var got = $"{q:x8} {a:x8} {b:x8} {c:x8} {d:x8} active {active} in {isIn}, the list {Ccw.Unwrap(view) == Ccw.Unwrap(list)}, its owner {owner != IntPtr.Zero && Ccw.Unwrap(owner) == Ccw.Unwrap(p)}";
        Check(got == "00000000 00000000 00000000 00000000 00000000 active 1 in 1, the list True, its owner True", $"SemanticZoom: {got}");
        foreach (var x in new[] { p, z, view, owner, list }) if (x != IntPtr.Zero) Ccw.ComRelease(x);
    }

    /* a trigger that is not StateTrigger itself: its value follows the control the template is applied to, also when that changes later */
    static void OwnTriggerInTemplate()
    {
        var x = System.Xml.Linq.XElement.Parse("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'><Setter Property='Template'><Setter.Value>" +
            "<ControlTemplate TargetType='Button'><Grid><VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='G'><VisualState x:Name='On'><VisualState.StateTriggers>" +
            "<AdaptiveTrigger><AdaptiveTrigger.MinWindowWidth><Binding Path='FontSize'><Binding.RelativeSource><RelativeSource Mode='TemplatedParent'/></Binding.RelativeSource></Binding></AdaptiveTrigger.MinWindowWidth></AdaptiveTrigger>" +
            "</VisualState.StateTriggers></VisualState></VisualStateGroup></VisualStateManager.VisualStateGroups></Grid></ControlTemplate></Setter.Value></Setter></Style>");
        XbfLoader.RelativeSourceBindings(x);
        TemplateKeyFrames.Rewrite(x, "using:XamlShim.Abi");
        var button = new Mux.Controls.Button { FontSize = 21, Style = (Mux.Style)Mux.Markup.XamlReader.Load(x.ToString()) };
        button.ApplyTemplate();
        var root = (Mux.FrameworkElement)Mux.Media.VisualTreeHelper.GetChild(button, 0);
        var trigger = (Mux.AdaptiveTrigger)Mux.VisualStateManager.GetVisualStateGroups(root)[0].States[0].StateTriggers[0];
        var first = trigger.MinWindowWidth;
        button.FontSize = 33;
        Check(first == 21 && trigger.MinWindowWidth == 33, $"a trigger's binding to the templated parent: {first}, then {trigger.MinWindowWidth}");
    }

    /* a member written with the name of the application's base class that declares it, generic or not; attached properties stay */
    static void InheritedMembersOfApplication()
    {
        var x = System.Xml.Linq.XElement.Parse("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:a='using:App.Anim' xmlns:b='using:App.Base'>" +
            "<a:Fade Grid.Row='1' Timeline.Duration='5' Timeline_x0060_1_x003C_System.Double_x003E_.From='0' b:Trigger.Count='7' a:Trigger.Part='p' Own='x'><b:Trigger.Value>v</b:Trigger.Value><b:Other.Value>o</b:Other.Value></a:Fade><TextBlock Grid.Row='2'/></Grid>");
        InheritedMembers.Rewrite(x, type => type == "App.Anim.Fade" ? ["App.Base.Timeline`1<System.Double>", "App.Base.Timeline", "App.Base.Trigger"] : []);
        var fade = x.Elements().First();
        var got = string.Join(" ", fade.Attributes().Select(a => $"{a.Name.LocalName}={a.Value}").Concat(fade.Elements().Select(e => $"{e.Name.LocalName}:{e.Name.NamespaceName}"))) +
                  " / " + string.Join(" ", x.Elements().Last().Attributes().Select(a => a.Name.LocalName));
        Check(got == "Grid.Row=1 Duration=5 From=0 Count=7 Trigger.Part=p Own=x Fade.Value:using:App.Anim Other.Value:using:App.Base / Grid.Row", $"inherited members: {got}");
    }

    /* the attached properties whose classes have to register them before the page is read: the application's, with a prefix; not the framework's */
    static void AttachedPropertiesOfAPage()
    {
        var x = System.Xml.Linq.XElement.Parse("<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' xmlns:a='using:App.Lists' xmlns:m='using:Microsoft.UI.Xaml.Controls'>" +
            "<Border x:Name='B' Grid.Row='1' a:Safe.Items='{StaticResource All}' m:TeachingTip.Kind='1'/><TextBlock a:Panel.Part='Head' Text='a.b'/></Grid>");
        var got = string.Join(" ", NativeControls.AttachedUses(x, (ns, name) => ns.NamespaceName.StartsWith("using:App", StringComparison.Ordinal) ? ns.NamespaceName[6..] + "." + name : null).Select(u => $"{u.Owner}/{u.Member}"));
        Check(got == "App.Lists.Safe/Items App.Lists.Panel/Part", $"attached properties of a page: {got}");
    }

    static readonly string[] nullableNames = ["System.Nullable`1[[System.Double, System.Private.CoreLib]], System.Private.CoreLib", "Windows.Foundation.IReference`1<Boolean>",
                                              "System.Nullable`1[[App.Kind, App]]", "System.Double"];
    static readonly Mux.DependencyProperty maybeTime = Mux.DependencyProperty.RegisterAttached("MaybeTime",
        NativeTypes.NullableOf("System.Nullable`1[[System.TimeSpan, System.Private.CoreLib, Version=4.0.0.0]], System.Private.CoreLib")!, typeof(SelfTest), new Mux.PropertyMetadata(null));

    /* an application's TimeSpan? and double? properties: their type, and a <Duration> resource as the value */
    static void NullableProperties()
    {
        var names = string.Join(" ", nullableNames
            .Select(n => NativeTypes.NullableOf(n) is { } t ? Nullable.GetUnderlyingType(t)!.Name : "none"));
        var convert = typeof(Mux.FrameworkElement).Assembly.GetType("Uno.UI.DataBinding.BindingPropertyHelper")!
            .GetMethod("Convert", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic, null, [typeof(Type), typeof(object)], null)!;
        var time = convert.Invoke(null, [typeof(TimeSpan?), new Mux.Duration(TimeSpan.FromSeconds(3))]);
        var button = new Mux.Controls.Button();
        button.SetValue(maybeTime, time);
        Check(names == "Double Boolean none none" && button.GetValue(maybeTime) is TimeSpan { TotalSeconds: 3 }, $"nullable properties: {names}, {button.GetValue(maybeTime)}");
    }

    /* a composable factory whose method takes arguments: the automation peer of an element, by itself and derived from */
    static unsafe void PeerOfOwner()
    {
        var button = new Mux.Controls.Button { Name = "Owner" };
        var factory = Ccw.Get(FactoryTable.Create["Windows.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer"](), Iids.UI_Xaml_Automation_Peers_IFrameworkElementAutomationPeerFactory);
        var owner = Ccw.Get(Shim.For(button), Iids.UI_Xaml_IFrameworkElement);
        IntPtr inner = IntPtr.Zero, peer = IntPtr.Zero, statics = IntPtr.Zero, back = IntPtr.Zero;
        int hr = UI_Xaml_Automation_Peers_IFrameworkElementAutomationPeerFactory_Call.CreateInstanceWithOwner(factory, owner, IntPtr.Zero, &inner, &peer), q = -1, o = -1;
        if (hr >= 0 && (q = Ccw.QueryInterface(peer, Iids.UI_Xaml_Automation_Peers_IFrameworkElementAutomationPeer, out statics)) >= 0)
            o = UI_Xaml_Automation_Peers_IFrameworkElementAutomationPeer_Call.get_Owner(statics, &back);
        Check(hr == 0 && q == 0 && o == 0 && back != IntPtr.Zero && Shim.UnoOf(back) == button, $"the peer of an owner: {hr:x8} {q:x8} {o:x8} {(back == IntPtr.Zero ? "none" : Shim.UnoOf(back)?.GetType().Name)}");
        foreach (var p in new[] { factory, owner, inner, peer, statics, back }) if (p != IntPtr.Zero) Ccw.ComRelease(p);
    }

    /* EffectiveViewportChangedEventArgs.BringIntoViewDistanceX, Y: through the viewports from the nearest outwards (UIElementLayout.cpp's cases) */
    static void BringIntoViewDistance()
    {
        var m = typeof(Mux.EffectiveViewportChangedEventArgs).GetMethod("BringIntoViewDistance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        double Of(double offset, double length, params (double, double)[] viewports) => (double)m.Invoke(null, [offset, length, viewports.ToList()])!;
        var got = string.Join(" ", new[] { Of(10, 20, (0, 100)), Of(150, 20, (0, 100)), Of(-30, 20, (0, 100)), Of(-10, 200, (0, 100)), Of(150, 20, (0, 100), (500, 100)), Of(0, 10) }
            .Select(d => d.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Check(got == "0 70 30 0 490 Infinity", $"distance to bring an element into view: {got}");
    }

    sealed class OwnList : Mux.DependencyObjectCollection;

    /* a list class of the application as an object: the application's own, not a wrapper of the list it holds */
    static void ListOfApplicationAsObject()
    {
        static string ClassOf(IntPtr p) => Ccw.Unwrap(p)?.RuntimeClassName ?? "none";
        OwnList plain = new(), own = new();
        var native = Ccw.Get(Shim.For(own));
        var type = typeof(NativeControls);
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var natives = type.GetField("natives", hidden)!.GetValue(null)!;
        var reference = Activator.CreateInstance(type.GetNestedType("NativeRef", hidden)!, hidden, null, [native], null)!;
        natives.GetType().GetMethod("AddOrUpdate")!.Invoke(natives, [own, reference]);
        IntPtr a = Boxing.Box(plain), b = Boxing.Box(own);
        Check(ClassOf(a).Contains("IVector", StringComparison.Ordinal) && Ccw.Unwrap(b) == Ccw.Unwrap(native) && !ClassOf(b).Contains("IVector", StringComparison.Ordinal),
              $"a list class of the application as an object: {ClassOf(b)}, without one {ClassOf(a)}");
        foreach (var p in new[] { a, b, native }) Ccw.ComRelease(p);
    }

    /* two files that mean two namespaces by one prefix, in one dictionary: each style keeps its type */
    static void PrefixesOfTwoFiles()
    {
        var dict = System.Xml.Linq.XElement.Parse("<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:local='using:One' xmlns:more='using:Three'>" +
            "<Style TargetType='local:Card'/><Style TargetType='Button'/>" +
            "<ResourceDictionary xmlns:local='using:Two'><Style TargetType='local:Card'/><Style xmlns:local='using:Three' TargetType='local:Card'/><Style TargetType='local:Other'/></ResourceDictionary></ResourceDictionary>");
        XbfLoader.TargetTypePrefixes(dict);
        var got = string.Join(" ", dict.Descendants().Select(d => d.Attribute("TargetType")).OfType<System.Xml.Linq.XAttribute>().Select(a =>
            a.Value.IndexOf(':') is var c && c > 0 ? dict.GetNamespaceOfPrefix(a.Value[..c])?.NamespaceName + a.Value[c..] : a.Value));
        Check(got == "using:One:Card Button using:Two:Card using:Three:Card using:Two:Other", $"one prefix for two namespaces: {got}");
    }

    /* an application's class that makes an object of its base class before its own base object (a field): the stand-in waits for the
     * second one; and an object that is not over its stand-in is given to the application itself */
    static void BaseObjectAfterFields()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var type = typeof(NativeControls);
        System.Reflection.FieldInfo pending = type.GetField("pending", hidden)!, skip = type.GetField("skip", hidden)!, made = type.GetField("made", hidden)!;
        const string name = "Windows.UI.Xaml.DependencyObjectCollection";
        OwnList own = new();
        List<object> list = [];
        object? a, b, c;
        try
        {
            pending.SetValue(null, own); skip.SetValue(null, 1); made.SetValue(null, list);
            (a, b, c) = (ShimFactory.CreateUno(name), ShimFactory.CreateUno(name), ShimFactory.CreateUno(name));
        }
        finally { pending.SetValue(null, null); skip.SetValue(null, 0); made.SetValue(null, null); }
        Check(a != own && b == own && c != own && c != null && list.Count == 3 && list[0] == a && list[1] == own && list[2] == c, $"the base object after a field's: {list.Count} made, the stand-in is number {list.IndexOf(own)}");

        var natives = type.GetField("natives", hidden)!.GetValue(null)!;
        OwnList other = new();
        var native = Ccw.Get(Shim.For(other));
        natives.GetType().GetMethod("AddOrUpdate")!.Invoke(natives, [own, Activator.CreateInstance(type.GetNestedType("NativeRef", hidden)!, hidden, null, [native, true], null)!]);
        var boxed = Boxing.Box(own);
        Check(boxed == native, "an object that is not over its stand-in: the application gets its own");
        Ccw.ComRelease(boxed); Ccw.ComRelease(native);
    }

    /* the texts of x:Uid: a property, an attached one, over a value of the page; a brace; another file; and that Uno can read the result */
    static void TextsOfUid()
    {
        var entries = new Dictionary<string, List<XamlUid.Entry>>(StringComparer.OrdinalIgnoreCase);
        void Text(string name, string text) => XamlUid.Add(entries, name.Split('/'), text);
        Text("Resources/Title/Text", "{Home}");
        Text("Resources/Title/[using:Windows.UI.Xaml.Automation]AutomationProperties/Name", "heading");
        Text("Resources/Open/Content", "Open files");
        Text("Errors/Lost/Text", "lost");
        Text("Resources/Open.Other/Text", "no");
        var page = System.Xml.Linq.XElement.Parse("<StackPanel xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<TextBlock x:Uid='title' Text='of the page'/><Button x:Uid='Open'><Button.Content>old</Button.Content></Button><TextBlock x:Uid='/Errors/Lost'/><TextBlock x:Uid='Missing' Text='kept'/></StackPanel>");
        XamlUid.Apply(page, entries);
        string got;
        try
        {
            var panel = (Mux.Controls.StackPanel)Mux.Markup.XamlReader.Load(page.ToString());
            var title = (Mux.Controls.TextBlock)panel.Children[0];
            got = $"{title.Text}, {Mux.Automation.AutomationProperties.GetName(title)}, {((Mux.Controls.Button)panel.Children[1]).Content}, " +
                  $"{((Mux.Controls.TextBlock)panel.Children[2]).Text}, {((Mux.Controls.TextBlock)panel.Children[3]).Text}";
        }
        catch (Exception e) { got = e.Message + " " + page; }
        Check(got == "{Home}, heading, Open files, lost, kept", $"the texts of x:Uid: {got}");
    }

    /* x:Bind's conversion of a text to an enumeration outside XAML (KeyboardAccelerator.Key), and the way back to the application */
    static void TextToSystemEnum()
    {
        var key = NativeTypes.SystemEnum("Windows.System.VirtualKey");
        var converted = key == null ? null : Mux.Markup.XamlBindingHelper.ConvertValue(key, "O");
        var boxed = Boxing.Box(converted);
        var back = boxed == IntPtr.Zero ? null : StructReference.Read(boxed, typeof(Windows.System.VirtualKey));
        if (boxed != IntPtr.Zero) Ccw.ComRelease(boxed);
        Check(back is Windows.System.VirtualKey.O && NativeTypes.SystemEnum("Windows.System.Launcher") == null && NativeTypes.SystemEnum("App.Key") == null,
              $"a text as a VirtualKey: {converted} {back}");
    }

    /* what GetTemplateChild finds besides elements: the items of a submenu, visual states and their groups (Uno change 25) */
    static void PartsOfTemplate()
    {
        var control = (Mux.Controls.ContentControl)Mux.Markup.XamlReader.Load("<ContentControl xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<ContentControl.Template><ControlTemplate TargetType='ContentControl'><Grid><VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='Fades'><VisualState x:Name='FadeIn'/></VisualStateGroup></VisualStateManager.VisualStateGroups><AppBarButton><AppBarButton.Flyout><MenuFlyout><MenuFlyoutItem x:Name='First'/><MenuFlyoutSubItem><MenuFlyoutSubItem.Items>" +
            "<MenuFlyoutItem x:Name='Deep'/></MenuFlyoutSubItem.Items></MenuFlyoutSubItem></MenuFlyout></AppBarButton.Flyout></AppBarButton></Grid></ControlTemplate></ContentControl.Template></ContentControl>");
        control.ApplyTemplate();
        var find = typeof(Mux.Controls.Control).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                                              .First(m => m.Name == "GetTemplateChild" && !m.IsGenericMethod);
        object? Part(string name) => find.Invoke(control, [name]);
        Check(Part("Deep") is Mux.Controls.MenuFlyoutItem { Name: "Deep" } && Part("First") is Mux.Controls.MenuFlyoutItem && Part("Fades") is Mux.VisualStateGroup &&
              Part("FadeIn") is Mux.VisualState { Name: "FadeIn" } && Part("None") == null,
              $"the parts of a template: {Part("Deep")?.GetType().Name} {Part("First")?.GetType().Name} {Part("Fades")?.GetType().Name} {Part("FadeIn")?.GetType().Name}, a name that is not there: {Part("None")?.GetType().Name ?? "null"}, no name: {Part("")?.GetType().Name ?? "null"}");
    }

    /* the content of a control inside a border, a button and a view box of its template, written as an element */
    static void TemplateBindingAsContent()
    {
        foreach (var (holder, member) in new[] { ("Border", "Child"), ("Viewbox", "Child"), ("Button", "Content"), ("ScrollViewer", "Content") })
        {
            var style = System.Xml.Linq.XElement.Parse("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ContentControl'><Setter Property='Template'><Setter.Value>" +
                $"<ControlTemplate TargetType='ContentControl'><Grid><{holder}><TemplateBinding Property='Content'/></{holder}></Grid></ControlTemplate></Setter.Value></Setter></Style>");
            XbfLoader.ContentTemplateBindings(style);
            object? found = null, inside = new Mux.Controls.TextBlock { Text = "page" };
            try
            {
                var control = new Mux.Controls.ContentControl { Style = (Mux.Style)Mux.Markup.XamlReader.Load(style.ToString()), Content = inside };
                control.ApplyTemplate();
                var part = ((Mux.Controls.Grid)Mux.Media.VisualTreeHelper.GetChild(control, 0)).Children[0];
                found = part.GetType().GetProperty(member)!.GetValue(part);
            }
            catch (Exception e) { Ccw.Log($"template binding in a {holder}: {e.Message}"); }
            Check(ReferenceEquals(found, inside), $"a control's content in a {holder} of its template: {found?.GetType().Name ?? "nothing"}");
        }
    }

    sealed class SameText : Mux.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) => value is string v && parameter is string p && v == p;
        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }

    /* a state trigger in a control template whose condition is a binding to the control with a converter and a parameter from the resources */
    static void TriggerWithConverter()
    {
        var resources = Mux.Application.Current.Resources;
        resources["WexSameText"] = new SameText();
        try
        {
            var style = System.Xml.Linq.XElement.Parse("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ContentControl'>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ContentControl'><Grid><Grid.Resources><x:String x:Key='WexInline'>inline</x:String></Grid.Resources><VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='G'>" +
                "<VisualState x:Name='Hidden'/><VisualState x:Name='Inline'><VisualState.StateTriggers><StateTrigger><StateTrigger.IsActive>" +
                "<Binding Path='Tag' Converter='{StaticResource WexSameText}' ConverterParameter='{StaticResource WexInline}'><Binding.RelativeSource><RelativeSource Mode='TemplatedParent'/></Binding.RelativeSource></Binding>" +
                "</StateTrigger.IsActive></StateTrigger></VisualState.StateTriggers><VisualState.Setters><Setter Target='Pages.Visibility' Value='Visible'/></VisualState.Setters></VisualState>" +
                "</VisualStateGroup><VisualStateGroup x:Name='H'><VisualState x:Name='On'><VisualState.StateTriggers><StateTrigger><StateTrigger.IsActive>" +
                "<Binding Path='IsTabStop'><Binding.RelativeSource><RelativeSource Mode='TemplatedParent'/></Binding.RelativeSource></Binding></StateTrigger.IsActive></StateTrigger></VisualState.StateTriggers></VisualState>" +
                "</VisualStateGroup></VisualStateManager.VisualStateGroups><Border x:Name='Pages' Visibility='Collapsed'/></Grid></ControlTemplate></Setter.Value></Setter></Style>");
            XbfLoader.RelativeSourceBindings(style);
            var control = new Mux.Controls.ContentControl { Style = (Mux.Style)Mux.Markup.XamlReader.Load(style.ToString()) };
            var window = Mux.Window.Current?.Content as Mux.Controls.Panel;
            window?.Children.Add(control);
            control.ApplyTemplate();
            var root = (Mux.Controls.Grid)Mux.Media.VisualTreeHelper.GetChild(control, 0);
            var trigger = (Mux.StateTrigger)Mux.VisualStateManager.GetVisualStateGroups(root)[0].States[1].StateTriggers[0];
            var before = trigger.IsActive;
            control.Tag = "inline";
            var active = trigger.IsActive;
            control.Tag = "other";
            Check(!before && active && !trigger.IsActive, $"a state trigger bound to its control with a converter: {before} {active} {trigger.IsActive}");
            var plain = (Mux.StateTrigger)Mux.VisualStateManager.GetVisualStateGroups(root)[1].States[0].StateTriggers[0];
            control.IsTabStop = false;
            var off = plain.IsActive;
            control.IsTabStop = true;
            Check(!off && plain.IsActive, $"a state trigger bound to its control: {off} {plain.IsActive}");
            window?.Children.Remove(control);
            /* the condition is met before the template is read (Uno change 24): in the tree and outside of it */
            foreach (var live in new[] { true, false })
            {
                var early = new Mux.Controls.ContentControl { Tag = "inline", Style = (Mux.Style)Mux.Markup.XamlReader.Load(style.ToString()) };
                if (live) window?.Children.Add(early);
                early.ApplyTemplate();
                var pages = (Mux.Controls.Border)((Mux.Controls.Grid)Mux.Media.VisualTreeHelper.GetChild(early, 0)).Children[0];
                var shown = pages.Visibility;
                early.Tag = "other";
                Check(shown == Mux.Visibility.Visible && pages.Visibility == Mux.Visibility.Collapsed,
                      $"a visual state that is active when the template is read ({(live ? "in" : "outside")} the tree): {shown}, then {pages.Visibility}");
                window?.Children.Remove(early);
            }
        }
        catch (Exception e) { Check(false, $"a state trigger bound to its control with a converter: {e}"); }
        finally { resources.Remove("WexSameText"); }
    }

    /* list elements written out inside a template (the figures of a ring) */
    static void ListInTemplate()
    {
        var seen = "";
        try
        {
            var style = (Mux.Style)Mux.Markup.XamlReader.Load("<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ContentControl'>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ContentControl'><Path><Path.Data><PathGeometry><PathGeometry.Figures>" +
                "<PathFigureCollection><PathFigure><PathFigure.Segments><PathSegmentCollection><LineSegment Point='3,4'/><ArcSegment Point='5,6'/></PathSegmentCollection>" +
                "</PathFigure.Segments></PathFigure></PathFigureCollection></PathGeometry.Figures></PathGeometry></Path.Data></Path></ControlTemplate></Setter.Value></Setter></Style>");
            var control = new Mux.Controls.ContentControl { Style = style };
            control.ApplyTemplate();
            var path = Mux.Media.VisualTreeHelper.GetChildrenCount(control) > 0 ? Mux.Media.VisualTreeHelper.GetChild(control, 0) as Mux.Shapes.Path : null;
            seen = path?.Data is Mux.Media.PathGeometry { Figures: [{ Segments: { Count: var n } }] } ? $"{n} segments" : "no figure";
        }
        catch (Exception e) { seen = e.Message; }
        Check(seen == "2 segments", $"list elements inside a template: {seen}");
    }

    /* the list classes of the framework that have no interface but their list's: IVector on the very pointer a getter or an
     * activation gives (an application calls it without asking), under the class's own name */
    static void ListClasses()
    {
        var paragraph = new Mux.Documents.Paragraph();
        var grid = new Mux.Controls.Grid();
        var figure = new Mux.Media.PathGeometry { Figures = new Mux.Media.PathFigureCollection() };
        foreach (var (list, item, cls, element, iid) in new (object, object, string, string, Guid)[]
                 { (paragraph.Inlines, new Mux.Documents.Run { Text = "a" }, "Documents.InlineCollection", "Documents.Inline", Iids.UI_Xaml_Documents_IInline),
                   (grid.ColumnDefinitions, new Mux.Controls.ColumnDefinition(), "Controls.ColumnDefinitionCollection", "Controls.ColumnDefinition", Iids.UI_Xaml_Controls_IColumnDefinition),
                   (figure.Figures, new Mux.Media.PathFigure(), "Media.PathFigureCollection", "Media.PathFigure", Iids.UI_Xaml_Media_IPathFigure),
                   (new Mux.Media.Animation.TransitionCollection(), new Mux.Media.Animation.EntranceThemeTransition(), "Media.Animation.TransitionCollection",
                    "Media.Animation.Transition", Iids.UI_Xaml_Media_Animation_ITransition) })
        {
            IntPtr p = Boxing.Box(list), native = Ccw.Get(Shim.For(item), iid), first = IntPtr.Zero, name = IntPtr.Zero;
            var v = *(IntPtr**)p;
            uint size = 0;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)v[13])(p, native) | ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)v[7])(p, &size) |
                     ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)v[6])(p, 0, &first) | ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)v[4])(p, &name);
            int asked = Ccw.QueryInterface(p, PInterface.Iid($"pinterface({{913337e9-11a1-4345-a3a2-4e7f956e222d}};rc(Windows.UI.Xaml.{element};{PInterface.Sig(iid)}))"), out var vector);
            var given = Ccw.GetDefault(Shim.For(list));
            var className = HString.Read(name);
            HString.Delete(name);
            Check(hr == 0 && size == 1 && first == native && asked == 0 && given == vector && className == "Windows.UI.Xaml." + cls && Shim.UnoOf(p) == list,
                  $"{cls}: {hr:x}, size {size}, the item back {first == native}, IVector {asked:x}, the default interface {given == vector}, {className}, Uno's list back {Shim.UnoOf(p) == list}");
            foreach (var r in new[] { first, native, vector, given, p }) if (r != IntPtr.Zero) Ccw.ComRelease(r);
        }
        /* the interface Windows' Clock asks Paragraph.Inlines for */
        var inlines = PInterface.Iid($"pinterface({{913337e9-11a1-4345-a3a2-4e7f956e222d}};rc(Windows.UI.Xaml.Documents.Inline;{PInterface.Sig(Iids.UI_Xaml_Documents_IInline)}))");
        Check(inlines == new Guid("92ec9252-8ee3-55d6-84b4-30b635077778"), $"IVector<Inline> is {inlines}");
    }

    /* a composable class made without an outer object: the inner one is there, the object itself, with its own reference
     * (Windows 10; C#/WinRT releases it always) */
    static void ComposedInner()
    {
        var shim = new UI_Xaml_PropertyMetadata();
        shim.Set(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        IntPtr inner = IntPtr.Zero, result = IntPtr.Zero;
        int hr = Shim.Compose(shim, IntPtr.Zero, &inner, &result);
        var unknown = new Guid("00000000-0000-0000-c000-000000000046");
        Ccw.QueryInterface(inner, unknown, out var a);
        Ccw.QueryInterface(result, unknown, out var b);
        bool same = a != IntPtr.Zero && a == b;
        Ccw.ComRelease(a);
        Ccw.ComRelease(b);
        /* as C#/WinRT does; it throws for a null pointer. The count says nothing on x64 (Ccw.cs) */
        System.Runtime.InteropServices.Marshal.Release(inner);
        System.Runtime.InteropServices.Marshal.Release(result);
        Check(hr == 0 && same, $"composing without an outer object: {hr:x}, inner {inner != IntPtr.Zero}, same object {same}");
    }

    /* DependencyObjectCollection: a DependencyObject and a vector in one object */
    static void CollectionObject()
    {
        var uno = new Mux.DependencyObjectCollection();
        var item = new Mux.Controls.Border();
        var shim = Shim.For(uno);
        var iid = PInterface.Iid($"pinterface({{913337e9-11a1-4345-a3a2-4e7f956e222d}};rc(Windows.UI.Xaml.DependencyObject;{PInterface.Sig(Iids.UI_Xaml_IDependencyObject)}))");
        IntPtr p = Ccw.Get(shim, iid), child = Ccw.Get(Shim.For(item), Iids.UI_Xaml_IDependencyObject);
        uint size = 0;
        int append = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)p)[13])(p, child);
        int got = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)p)[7])(p, &size);
        int own = Ccw.QueryInterface(p, Iids.UI_Xaml_IDependencyObject, out var o);
        Check(append == 0 && got == 0 && size == 1 && own == 0 && uno.Count == 1 && uno[0] == item, $"DependencyObjectCollection: Append {append:x}, size {size}, IDependencyObject {own:x}");
        if (own == 0) Ccw.ComRelease(o);
        Ccw.ComRelease(child);
        Ccw.ComRelease(p);
    }

    /* lists of framework objects that have no class of their own: IVector of the element's class, one per list */
    static void FrameworkLists()
    {
        var state = new Mux.VisualState();
        state.StateTriggers.Add(new Mux.StateTrigger());
        var group = new Mux.VisualStateGroup();
        group.States.Add(state);
        foreach (var (list, cls, element) in new[] { ((object)state.StateTriggers, "Windows.UI.Xaml.StateTriggerBase", Iids.UI_Xaml_IStateTriggerBase),
                                                     (group.States, "Windows.UI.Xaml.VisualState", Iids.UI_Xaml_IVisualState) })
        {
            IntPtr p = Boxing.Box(list), again = Boxing.Box(list);
            int hr = Ccw.QueryInterface(p, PInterface.Iid($"pinterface({{913337e9-11a1-4345-a3a2-4e7f956e222d}};rc({cls};{PInterface.Sig(element)}))"), out var vector);
            uint size = 0;
            if (hr == 0) { ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)(*(IntPtr**)vector)[7])(vector, &size); Ccw.ComRelease(vector); }
            bool back = Shim.UnoOf(p) == list;
            Check(hr == 0 && size == 1 && p == again && back, $"a list of {cls}: IVector {hr:x}, size {size}, the same object again {p == again}, Uno's list back {back}");
            Ccw.ComRelease(p);
            Ccw.ComRelease(again);
        }
    }

    /* structures as property values: out as an IReference<T> of Windows' type, and back the same */
    static void StructValues()
    {
        object[] values = [new Mux.Thickness(1, 2, 3, 4), new Mux.CornerRadius(5, 6, 7, 8), new Mux.GridLength(2, Mux.GridUnitType.Star), Mux.GridLength.Auto,
                           new Mux.Duration(TimeSpan.FromMilliseconds(250)), Mux.Duration.Forever, Mux.Duration.Automatic,
                           Windows.UI.Color.FromArgb(1, 2, 3, 4), new Windows.UI.Text.FontWeight(700),
                           new Windows.Foundation.Point(1, 2.5), new Windows.Foundation.Size(3, 4), new Windows.Foundation.Rect(1, 2, 3, 4),
                           Mux.Visibility.Collapsed, Mux.Media.Stretch.UniformToFill];
        foreach (var v in values)
        {
            var p = Boxing.Box(v);
            var back = StructReference.Read(p, v.GetType());
            Ccw.ComRelease(p);
            Check(v.Equals(back), $"a structure as a value: {v.GetType().Name} {v} comes back as {back}");
        }
    }

    /* Application.UnhandledException reaches Uno's running application and back */
    static void UnhandledExceptionEvent()
    {
        var args = (IUI_Xaml_IUnhandledExceptionEventArgs_Abi)Shim.For(System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Mux.UnhandledExceptionEventArgs)));
        int hr = 0;
        args.get_Exception(&hr);
        Check(typeof(Mux.Application).GetEvent("UnhandledException") != null && hr == unchecked((int)0x80004005), $"Application.UnhandledException: the event is Uno's, no exception gives {hr:x}");
    }

    /* weight 700 has a file of its own: emboldening the regular face would keep its widths */
    static void BoldFace()
    {
        static double Width(ushort weight)
        {
            var t = new Microsoft.UI.Xaml.Controls.TextBlock { Text = "Hamburgefonstiv", FontSize = 40, FontWeight = new Windows.UI.Text.FontWeight(weight) };
            t.Measure(new Windows.Foundation.Size(2000, 200));
            return t.DesiredSize.Width;
        }
        /* the files are loaded behind the first measure, which has to do with another font; the dispatcher has to run */
        double regular = 0, bold = 0;
        var msg = stackalloc byte[64];
        for (var i = 0; i < 60 && (regular == 0 || Math.Abs(bold - regular) <= 1); i++)
        {
            (regular, bold) = (Width(400), Width(700));
            while (PeekMessageW(msg, IntPtr.Zero, 0, 0, 1) != 0) _ = DispatchMessageW(msg);
            Thread.Sleep(50);
        }
        Check(regular > 0 && Math.Abs(bold - regular) > 1, $"weight 700 is another face than 400: {bold} and {regular} wide");
    }

    /* the palette's colours are the application's accent resources, and a system brush made from one follows */
    static void AccentColors()
    {
        var palette = new byte[32];
        for (var i = 0; i < palette.Length; i++) palette[i] = (byte)(i * 7 + 1);
        var d = SystemAccent.Resources(palette);
        Check(d["SystemAccentColor"] is Windows.UI.Color { A: 255, R: 85, G: 92, B: 99 } &&
            d["SystemAccentColorLight2"] is Windows.UI.Color { R: 29, G: 36, B: 43 }, "accent colours come from the palette");
        var own = SystemAccent.Resources();
        var app = Mux.Application.Current.Resources;
        Check(SystemAccent.Names.All(n => app.TryGetValue(n, out var v) && Equals(v, own[n])), "the application's resources have the user's accent");
        var brush = app["SystemControlHighlightAccentBrush"] as Mux.Media.SolidColorBrush;
        Check(brush != null && Equals(brush.Color, own["SystemAccentColor"]), $"a system accent brush has it: {brush?.Color}");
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

    /* BXAML-51: a Guid boxes (Windows' PropertyValue.CreateGuid) and unboxes (GetGuid) unchanged, and a focus change's
     * CorrelationId reaches the application through the generated vtable (Guid as a blittable struct) */
    static void GuidValues()
    {
        var id = new Guid("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0");
        IntPtr p = IntPtr.Zero;
        object? back = null;
        string error = "";
        try { p = Boxing.BoxObject(id); back = Boxing.Unbox(p); }
        catch (Exception e) { error = e.Message; }
        Check(back is Guid g && g == id, $"a Guid boxes and unboxes unchanged: {back} {error}");
        if (p != IntPtr.Zero) Ccw.ComRelease(p);

        var ctor = typeof(Mux.Input.FocusManagerGotFocusEventArgs).GetConstructor(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
            [typeof(Mux.DependencyObject), typeof(Guid)]);
        Guid read = Guid.Empty;
        int hr = -1;
        if (ctor != null)
        {
            var args = ctor.Invoke([null, id]);
            var abi = Ccw.Get(Shim.For(args));
            hr = Ccw.QueryInterface(abi, Iids.UI_Xaml_Input_IFocusManagerGotFocusEventArgs, out var typed);
            Ccw.ComRelease(abi);
            if (hr >= 0)
            {
                hr = UI_Xaml_Input_IFocusManagerGotFocusEventArgs_Call.get_CorrelationId(typed, &read);
                Ccw.ComRelease(typed);
            }
        }
        Check(ctor != null && hr == 0 && read == id, $"FocusManagerGotFocusEventArgs.CorrelationId through its vtable: {(ctor == null ? "no constructor" : $"{hr:x8} {read}")}");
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

    /* a page sets properties of its root while the application's object is still being made: its object is known just as long */
    static void RootAttributesFindObject()
    {
        var self = Activator.CreateInstance(System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new("RootAttributes"), System.Reflection.Emit.AssemblyBuilderAccess.Run)
            .DefineDynamicModule("m").DefineType("My.Card", System.Reflection.TypeAttributes.Public, typeof(Mux.Controls.ContentPresenter)).CreateType())!;
        IntPtr during = 0;
        NativeControls.WhileLoading(self, 4711, () => during = NativeControls.NativeOf(self));
        Check(during == 4711 && NativeControls.NativeOf(self) == IntPtr.Zero, $"the object of a page's root while it loads: {during}, after it {NativeControls.NativeOf(self)}");
    }

    /* the stand-in of an application's object is a command for Uno's Command properties; without a native object it does nothing */
    static void StandInCommand()
    {
        var builder = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new("StandInCommand"), System.Reflection.Emit.AssemblyBuilderAccess.Run)
            .DefineDynamicModule("m").DefineType("My.ScrollCommand", System.Reflection.TypeAttributes.Public, typeof(NativeStandInObject));
        NativeCommands.Define(builder);
        var command = Activator.CreateInstance(builder.CreateType()) as System.Windows.Input.ICommand;
        var button = new Mux.Controls.Button { Command = command };
        string error = "";
        try { command!.Execute(null); button.Command = null; } catch (Exception e) { error = e.Message; }
        Check(command != null && !command.CanExecute(null) && error == "", $"the stand-in of an application's object is a command: {command != null} {error}");
    }

    /* a part of the parent's size: under a container, under an element, after the parent changed, with a size and an offset of its own; and the order of children */
    static void RelativeSizes()
    {
        var grid = new Mux.Controls.Grid();
        var element = Mux.Hosting.ElementCompositionPreview.GetElementVisual(grid);
        var c = element.Compositor;
        Microsoft.UI.Composition.ContainerVisual parent = c.CreateContainerVisual(), other = c.CreateContainerVisual();
        Microsoft.UI.Composition.Visual v = c.CreateSpriteVisual(), w = c.CreateSpriteVisual(), x = c.CreateSpriteVisual();
        parent.Size = new(100, 50); other.Size = new(10, 20);
        IntPtr av = Boxing.BoxAs(v, Iids.UI_Composition_IVisual), av2 = Boxing.BoxAs(v, Iids.UI_Composition_IVisual2), aw = Boxing.BoxAs(w, Iids.UI_Composition_IVisual), ax = Boxing.BoxAs(x, Iids.UI_Composition_IVisual);
        IntPtr children = Boxing.BoxAs(parent.Children, Iids.UI_Composition_IVisualCollection), others = Boxing.BoxAs(other.Children, Iids.UI_Composition_IVisualCollection);
        var said = new List<string>();
        void Say(string what) => said.Add($"{what} {v.Size.X},{v.Size.Y} at {v.Offset.X},{v.Offset.Y}");
        System.Numerics.Vector2 own;
        System.Numerics.Vector3 place;
        int hr = UI_Composition_IVisual2_Call.put_RelativeSizeAdjustment(av2, new(1, 0.5f)); Say("alone");
        hr |= UI_Composition_IVisualCollection_Call.InsertAtTop(children, av); Say("in");
        parent.Size = new(200, 80); Say("grown");
        hr |= UI_Composition_IVisual_Call.put_Size(av, new(-10, 5)); Say("own size");
        hr |= UI_Composition_IVisual2_Call.put_RelativeOffsetAdjustment(av2, new(0.5f, 1, 0)); hr |= UI_Composition_IVisual_Call.put_Offset(av, new(1, 2, 0)); Say("offset");
        hr |= UI_Composition_IVisual_Call.get_Size(av, &own); hr |= UI_Composition_IVisual_Call.get_Offset(av, &place);
        said.Add($"read {own.X},{own.Y} at {place.X},{place.Y}");
        hr |= UI_Composition_IVisualCollection_Call.Remove(children, av); hr |= UI_Composition_IVisualCollection_Call.InsertAtBottom(others, av); Say("moved");
        hr |= UI_Composition_IVisualCollection_Call.Remove(others, av);
        element.Size = new(300, 100);
        var statics = new UI_Xaml_Hosting_ElementCompositionPreview_Factory();
        var ag = Boxing.BoxAs(grid, Iids.UI_Xaml_IUIElement);
        hr |= statics.SetElementChildVisual(ag, av); Say("in an element");
        element.Size = new(30, 10); Say("element smaller");
        hr |= UI_Composition_IVisual2_Call.put_RelativeOffsetAdjustment(av2, default); hr |= UI_Composition_IVisual2_Call.put_RelativeSizeAdjustment(av2, default); Say("none");
        const string want = "alone 0,0 at 0,0; in 100,25 at 0,0; grown 200,40 at 0,0; own size 190,45 at 0,0; offset 190,45 at 101,82; read -10,5 at 1,2; moved 0,15 at 6,22; in an element 290,55 at 151,102; "
                          + "element smaller 20,10 at 16,12; none -10,5 at 1,2";
        var got = string.Join("; ", said);
        Check(hr == 0 && got == want, $"a visual with a part of its parent's size: {hr:x8} {(got == want ? "as documented" : got)}");
        /* only the offset relative: an animation of the size, the application's own, goes on when the visual comes into a parent */
        var y = c.CreateSpriteVisual(); var ay2 = Boxing.BoxAs(y, Iids.UI_Composition_IVisual2); var ay = Boxing.BoxAs(y, Iids.UI_Composition_IVisual);
        other.Size = new(10, 20);
        hr = UI_Composition_IVisual2_Call.put_RelativeOffsetAdjustment(ay2, new(1, 1, 0));
        var sized = c.CreateExpressionAnimation("o.Size * 2"); sized.SetReferenceParameter("o", other); y.StartAnimation("Size", sized);
        hr |= UI_Composition_IVisualCollection_Call.InsertAtTop(others, ay);
        other.Size = new(30, 40);
        Check(hr == 0 && y.Size == new System.Numerics.Vector2(60, 80) && y.Offset == new System.Numerics.Vector3(30, 40, 0), $"a relative offset beside an animation of the size: {hr:x8} {y.Size} {y.Offset}");
        Ccw.ComRelease(ay); Ccw.ComRelease(ay2);
        /* aw at the bottom; ax above it, av below it: v w x; and one that is not there */
        hr = statics.SetElementChildVisual(ag, IntPtr.Zero);
        parent.Children.RemoveAll(); other.Children.RemoveAll(); v.Parent?.Children.Remove(v);
        hr |= UI_Composition_IVisualCollection_Call.InsertAtTop(children, aw); hr |= UI_Composition_IVisualCollection_Call.InsertAbove(children, ax, aw); hr |= UI_Composition_IVisualCollection_Call.InsertBelow(children, av, aw);
        var order = string.Concat(parent.Children.Select(k => k == v ? "v" : k == w ? "w" : k == x ? "x" : "?"));
        int missing = UI_Composition_IVisualCollection_Call.InsertAbove(others, aw, av);
        Check(hr == 0 && order == "vwx" && missing < 0, $"visuals above and below another: {hr:x8} {order}, beside one that is not there {missing:x8}");
        foreach (var p in new[] { av, av2, aw, ax, children, others, ag }) Ccw.ComRelease(p);
    }

    /* Uno tells the listeners of a change from the end of their list. One that changes the same object again on the way goes through the list once more and takes
     * out those that are gone, and the list is shorter then (own Uno.UI.Composition.dll, point 37) */
    static void ShorterListeners()
    {
        var c = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        var set = c.CreatePropertySet();
        set.InsertScalar("x", 1); set.InsertScalar("y", 0);
        Microsoft.UI.Composition.ExpressionAnimation Formula(string text) { var a = c.CreateExpressionAnimation(text); a.SetReferenceParameter("s", set); return a; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void Gone() { for (int i = 0; i < 12; i++) c.CreateContainerVisual().StartAnimation("Size", Formula("Vector2(s.x, s.x)")); }
        var stays = c.CreateContainerVisual(); stays.StartAnimation("Size", Formula("Vector2(s.x, s.x)"));
        Gone();
        set.StartAnimation("y", Formula("s.x * 2"));
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        string error = "";
        try { set.InsertScalar("x", 7); } catch (Exception e) { error = e.GetType().Name; }
        set.TryGetScalar("y", out var y);
        Check(error == "" && stays.Size.X == 7 && y == 14, $"a list of listeners that gets shorter while they are told: {stays.Size.X} {y} {error}");
    }

    /* new brushes start as Windows' do */
    static void BrushDefaults()
    {
        var c = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        IntPtr abi = Boxing.BoxAs(c, Iids.UI_Composition_ICompositor), abi4 = Boxing.BoxAs(c, Iids.UI_Composition_ICompositor4), abiR = Boxing.BoxAs(c, Iids.UI_Composition_ICompositorWithRadialGradient);
        IntPtr surface = 0, linear = 0, radial = 0;
        int hr = UI_Composition_ICompositor_Call.CreateSurfaceBrush(abi, &surface) | UI_Composition_ICompositor4_Call.CreateLinearGradientBrush(abi4, &linear)
               | UI_Composition_ICompositorWithRadialGradient_Call.CreateRadialGradientBrush(abiR, &radial);
        var s = Shim.UnoOf(surface) as Microsoft.UI.Composition.CompositionSurfaceBrush;
        var l = Shim.UnoOf(linear) as Microsoft.UI.Composition.CompositionLinearGradientBrush;
        var r = Shim.UnoOf(radial) as Microsoft.UI.Composition.CompositionRadialGradientBrush;
        var got = $"{l?.MappingMode} {l?.StartPoint} {l?.EndPoint} {l?.ExtendMode}; {r?.MappingMode} {r?.EllipseCenter} {r?.EllipseRadius}; {s?.Stretch} {s?.HorizontalAlignmentRatio} {s?.VerticalAlignmentRatio}";
        Check(hr == 0 && got == "Relative <0, 0> <1, 0> Clamp; Relative <0.5, 0.5> <0.5, 0.5>; Uniform 0.5 0.5", $"what new brushes start with: {hr:x8} {got}");
        foreach (var p in new[] { abi, abi4, abiR, surface, linear, radial }) if (p != IntPtr.Zero) Ccw.ComRelease(p);
    }

    /* CompositionVisualSurface: a picture counts neither the opacity and visibility of its source nor those of the source's ancestors, only its own (measured on Windows 10 22H2
     * by surf-probe.cpp: a red source on white, beside it its picture), and the frame draws the source as if there were no picture of it. Painted whole, without a damage
     * region: which part of a window is painted again is not seen here */
    static void SurfaceSources()
    {
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var c = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        var red = Windows.UI.Color.FromArgb(255, 255, 0, 0);
        var skia = System.Reflection.Assembly.Load("Uno.UI.Composition.Skia");
        object Make(Type type, params object[] given) => type.GetConstructors(all).OrderBy(k => k.GetParameters().Length)
            .First(k => given.All(g => k.GetParameters().Any(q => q.ParameterType.IsInstanceOfType(g))))
            is var ctor ? ctor.Invoke(ctor.GetParameters().Select(q => given.FirstOrDefault(q.ParameterType.IsInstanceOfType) ?? (q.HasDefaultValue ? q.DefaultValue : q.ParameterType.IsValueType ? Activator.CreateInstance(q.ParameterType) : null)).ToArray()) : null!;
        var factory = Make(skia.GetTypes().First(t => t.Name == "SkiaDrawingFactory"));
        var sessionType = skia.GetTypes().First(t => t.Name == "SkiaDrawingSession");
        var render = typeof(Microsoft.UI.Composition.Visual).GetMethod("RenderRootVisual", all)!;
        using var bitmap = new SkiaSharp.SKBitmap(200, 600);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        void Frame(Microsoft.UI.Composition.Visual root)
        {
            canvas.Clear(SkiaSharp.SKColors.White);
            var session = Make(sessionType, canvas, factory);
            render.Invoke(root, [session, System.Numerics.Vector2.Zero, null]);
            canvas.Flush();
        }
        string At(int x, int y) { var k = bitmap.GetPixel(x, y); return k.Red < 250 || k.Blue > 250 ? k.Green > 250 ? "none" : "other" : k.Green < 5 ? "full" : k.Green is > 120 and < 136 ? "half" : $"{k}"; }
        Microsoft.UI.Composition.SpriteVisual Box(float x, float y)
        {
            var v = c.CreateSpriteVisual(); v.Size = new(40, 40); v.Offset = new(x, y, 0); v.Brush = c.CreateColorBrush(red);
            return v;
        }
        Microsoft.UI.Composition.SpriteVisual Picture(Microsoft.UI.Composition.Visual source, float x, float y, bool masked = false)
        {
            var s = c.CreateVisualSurface(); s.SourceVisual = source; s.SourceSize = new(40, 40);
            var v = Box(x, y); v.Brush = c.CreateSurfaceBrush(s);
            if (masked) { var m = c.CreateMaskBrush(); m.Source = v.Brush; m.Mask = c.CreateColorBrush(red); v.Brush = m; }
            return v;
        }
        var root = c.CreateContainerVisual(); root.Size = new(200, 600);
        var said = new List<string>();
        var sources = new List<Microsoft.UI.Composition.SpriteVisual>();
        var cases = new (float Own, bool Visible, float Parent, bool ParentVisible, float Shown, bool First, bool Masked)[]
        {
            (1, true, 1, true, 1, false, false), (0.5f, true, 1, true, 1, false, false), (0.5f, true, 1, true, 1, true, false), (0, true, 1, true, 1, false, false), (1, false, 1, true, 1, false, false),
            (1, true, 0.5f, true, 1, true, false), (1, true, 0, true, 1, false, false), (1, true, 1, false, 1, false, false), (1, true, 1, true, 0.5f, false, false), (0, true, 1, true, 0.5f, false, true),
        };
        const string want = "full full, half full, half full, none full, none full, half full, none full, none full, full half, none half";
        for (int i = 0; i < cases.Length; i++)
        {
            var k = cases[i];
            var parent = c.CreateContainerVisual(); parent.Size = new(40, 40); parent.Offset = new(10, 10 + 50 * i, 0); parent.Opacity = k.Parent; parent.IsVisible = k.ParentVisible;
            var s = Box(0, 0); s.Opacity = k.Own; s.IsVisible = k.Visible; parent.Children.InsertAtTop(s); sources.Add(s);
            var picture = Picture(s, 100, 10 + 50 * i, k.Masked); picture.Opacity = k.Shown;
            /* the picture before or after its source in the frame: whoever comes first records */
            if (k.First) { root.Children.InsertAtTop(picture); root.Children.InsertAtTop(parent); } else { root.Children.InsertAtTop(parent); root.Children.InsertAtTop(picture); }
        }
        string error = "", loop = "";
        try
        {
            string Read() => string.Join(", ", cases.Select((_, i) => At(30, 30 + 50 * i) + " " + At(120, 30 + 50 * i)));
            for (int pass = 0; pass < 3; pass++) { Frame(root); if (Read() != want) said.Add($"frame {pass}: {Read()}"); }
            /* the visible source changes: the frame shows it */
            foreach (var s in sources) ((Microsoft.UI.Composition.CompositionColorBrush)s.Brush!).Color = Windows.UI.Color.FromArgb(255, 0, 0, 255);
            Frame(root);
            var blue = bitmap.GetPixel(30, 30); var blue2 = bitmap.GetPixel(120, 30);
            if (blue.Red > 5 || blue2.Red > 5) said.Add($"after a change {blue} {blue2}");
            /* the third row, whose picture comes first and must not take the change away from its source (own opacity 0.5) */
            var third = bitmap.GetPixel(30, 130); var third2 = bitmap.GetPixel(120, 130);
            if (third.Blue < 250 || third.Red is < 120 or > 136 || third2.Red > 5) said.Add($"after a change, picture first {third} {third2}");
            /* a source that contains the sprite with its picture: once, and no end of the program */
            var outer = c.CreateContainerVisual(); outer.Size = new(80, 40);
            var half = Box(0, 0); half.Size = new(20, 40); outer.Children.InsertAtTop(half); outer.Children.InsertAtTop(Picture(outer, 20, 0));
            var ring = c.CreateContainerVisual(); ring.Size = new(200, 600); ring.Children.InsertAtTop(outer);
            Frame(ring);
            loop = $"{At(10, 20)} {At(30, 20)} {At(50, 20)}";
        }
        catch (Exception e) { error = e.ToString(); }
        Check(said.Count == 0 && error == "" && loop == "full full none", $"pictures of visuals: {(said.Count == 0 ? "as on Windows" : string.Join("; ", said))}, a picture in itself {loop} {error}");
    }

    /* a dictionary of the application whose theme dictionaries name a colour (or, as an alias, a brush) of another one: each entry has the value of its own theme, whichever is
     * active while it is read. "Default" is what a theme gets that has no dictionary of its own; alone it has the values of the active theme */
    static void ThemedBrushes()
    {
        const string ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
        string Text(string entry, params string[] themes) => $"<ResourceDictionary {ns}><ResourceDictionary.ThemeDictionaries>" +
            string.Concat(themes.Select(k => $"<ResourceDictionary x:Key='{k}'>{entry}</ResourceDictionary>")) + "</ResourceDictionary.ThemeDictionaries></ResourceDictionary>";
        string Named(string colour) => $"<Color x:Key='WexInkColour'>{colour}</Color><SolidColorBrush x:Key='WexInkOwn' Color='{colour}'/>";
        const string black = "#FF000001", white = "#FFFFFFFE";
        var merged = Mux.Application.Current.Resources.MergedDictionaries;
        var core = Uno.UI.Xaml.Core.CoreServices.Instance;
        var wrong = new List<string>();
        int cases = 0;
        /* where the values come from: "Default" is the dark one in the first, the light one in the second */
        foreach (var source in new[] { "Light Default", "Default Dark" })
        {
            var names = source.Split(' ');
            var colours = (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load($"<ResourceDictionary {ns}><ResourceDictionary.ThemeDictionaries><ResourceDictionary x:Key='{names[0]}'>{Named(black)}</ResourceDictionary>" +
                $"<ResourceDictionary x:Key='{names[1]}'>{Named(white)}</ResourceDictionary></ResourceDictionary.ThemeDictionaries></ResourceDictionary>");
            merged.Add(colours);
            try
            {
            foreach (var alias in new[] { false, true })
                foreach (var active in new[] { Mux.Theme.Light, Mux.Theme.Dark })
                    foreach (var keys in new[] { "Light Default", "Default Light", "Light Dark", "Default Dark", "Light Dark Default", "Default", "Default HighContrast" })
                    {
                        var text = Text(alias ? "<StaticResource x:Key='WexInkBrush' ResourceKey='WexInkOwn'/>" : "<SolidColorBrush x:Key='WexInkBrush' Color='{StaticResource WexInkColour}'/>", keys.Split(' '));
                        Mux.ResourceDictionary brushes;
                        using (core.ScopeRequestedThemeForSubTree(active))
                            if (alias) { var e = System.Xml.Linq.XElement.Parse(text); brushes = XbfLoader.BuildDictionary(e, [e], "self-test"); }
                            else brushes = (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load(text);
                        merged.Add(brushes);
                        string At(Mux.Theme t) { using var scope = core.ScopeRequestedThemeForSubTree(t); return core.LookupThemeResource("WexInkBrush") is Mux.Media.SolidColorBrush s ? s.Color.R == 0 ? "black" : "white" : "none"; }
                        var got = $"{At(Mux.Theme.Light)} {At(Mux.Theme.Dark)}";
                        var want = keys is "Default" or "Default HighContrast" ? active == Mux.Theme.Light ? "black black" : "white white" : "black white";
                        cases++;
                        if (got != want) wrong.Add($"{(alias ? "alias" : "brush")} in {keys}, value in {source}, read while {active}: {got}");
                        merged.Remove(brushes);
                    }
            }
            finally { merged.Remove(colours); }
        }
        Check(cases == 56 && wrong.Count == 0, $"entries of a theme with a value from another dictionary, {cases} cases: {(wrong.Count == 0 ? "each its own theme's" : string.Join("; ", wrong))}");

        /* the same with the value in the resources of an element further out, which the alias is replaced with */
        wrong.Clear();
        cases = 0;
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var source in new[] { "Light Default", "Default Dark", "Light Dark" })
            foreach (var keys in new[] { "Light Default", "Default Dark", "Light Dark", "Light Dark Default" })
            {
                string Resources(string entries) => $"<Grid.Resources><ResourceDictionary><ResourceDictionary.ThemeDictionaries>{entries}</ResourceDictionary.ThemeDictionaries></ResourceDictionary></Grid.Resources>";
                var names = source.Split(' ');
                var page = System.Xml.Linq.XElement.Parse($"<Grid {ns}>" +
                    Resources($"<ResourceDictionary x:Key='{names[0]}'>{Named(black)}</ResourceDictionary><ResourceDictionary x:Key='{names[1]}'>{Named(white)}</ResourceDictionary>") + "<Grid>" +
                    Resources(string.Concat(keys.Split(' ').Select(k => $"<ResourceDictionary x:Key='{k}'><StaticResource x:Key='WexInkBrush' ResourceKey='WexInkOwn'/></ResourceDictionary>"))) + "</Grid></Grid>");
                XbfLoader.AliasResources(page);
                foreach (var k in keys.Split(' '))
                {
                    var made = page.Descendants().FirstOrDefault(e => e.Attribute(x + "Key")?.Value == "WexInkBrush" && e.Parent!.Attribute(x + "Key")?.Value == k);
                    var want = k == "Light" || (k == "Default" && keys == "Default Dark") ? black : white;
                    cases++;
                    if (made?.Attribute("Color")?.Value != want) wrong.Add($"{k} of {keys}, value in {source}: {made?.Attribute("Color")?.Value ?? made?.Name.LocalName ?? "gone"}");
                }
            }
        Check(cases == 27 && wrong.Count == 0, $"aliases of a theme with the value in an element further out, {cases} cases: {(wrong.Count == 0 ? "each its own theme's" : string.Join("; ", wrong))}");
    }

    static int drawingsMade;

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static int DrawingQueryInterface(IntPtr self, Guid* iid, IntPtr* result)
    {
        var known = *iid == Iids.Microsoft_UI_Xaml_Controls_IAnimatedVisualSource;
        *result = known ? self : IntPtr.Zero;
        return known ? 0 : unchecked((int)0x80004002);
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static int DrawingTryCreate(IntPtr self, IntPtr compositor, IntPtr* diagnostics, IntPtr* visual)
    {
        if (compositor != IntPtr.Zero) drawingsMade++;
        *diagnostics = *visual = IntPtr.Zero;
        return 0;
    }

    /* the stand-in of an application's object is a source for an animated icon and a player, as an element of a page; the application's object is asked for the
     * drawing, and one without an object shows nothing */
    static void StandInDrawing()
    {
        var builder = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new("StandInDrawing"), System.Reflection.Emit.AssemblyBuilderAccess.Run)
            .DefineDynamicModule("m").DefineType("My.Sparkle", System.Reflection.TypeAttributes.Public, typeof(NativeStandInObject));
        NativeCommands.Define(builder);
        NativeDrawings.Define(builder);
        var type = builder.CreateType();
        var compositor = Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor;
        var vtbl = (IntPtr*)System.Runtime.InteropServices.NativeMemory.AllocZeroed(7, (nuint)sizeof(IntPtr));
        vtbl[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&DrawingQueryInterface;
        vtbl[1] = vtbl[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&FakeReference;
        vtbl[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, IntPtr*, int>)&DrawingTryCreate;
        var fake = (IntPtr*)System.Runtime.InteropServices.NativeMemory.Alloc((nuint)sizeof(IntPtr));
        *fake = (IntPtr)vtbl;
        string error = "";
        int with = 0, without = 0, places = -1;
        try
        {
            drawingsMade = 0;
            var alone = (Mux.Controls.IAnimatedVisualSource2)Activator.CreateInstance(type)!;
            without = alone.TryCreateAnimatedVisual(compositor, out _) == null && alone.Markers.Count == 0 && drawingsMade == 0 ? 1 : 0;
            alone.SetColorProperty("Foreground", default);
            var drawing = (Mux.Controls.IAnimatedVisualSource2)Activator.CreateInstance(type)!;
            NativeControls.WhileLoading(drawing, (IntPtr)fake, () =>
            {
                drawing.TryCreateAnimatedVisual(compositor, out _);
                with = drawingsMade;
                places = drawing.Markers.Count;
                _ = new Mux.Controls.AnimatedIcon { Source = drawing };
                _ = new Mux.Controls.AnimatedVisualPlayer { Source = drawing };
            });
        }
        catch (Exception e) { error = e.ToString(); }
        Check(error == "" && without == 1 && with == 1 && places == 0, $"the stand-in of an application's object is an animated drawing: without an object {without}, asked {with} times, {places} markers {error}");
    }

    /* the compositor is a DirectComposition device too, the same object, and is still a Compositor first */
    static void CompositorAsDevice()
    {
        var abi = Boxing.BoxAs(Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor, Iids.UI_Composition_ICompositor);
        int hr = Ccw.QueryInterface(abi, UI_Composition_Compositor.IID_IDCompositionDevice, out var device);
        Check(abi != IntPtr.Zero && hr == 0 && device != IntPtr.Zero, $"the compositor as IDCompositionDevice: {hr:x8}");
        if (hr < 0) return;
        var v = *(IntPtr**)device;
        int commit = ((delegate* unmanaged[Stdcall]<IntPtr, int>)v[3])(device), wait = ((delegate* unmanaged[Stdcall]<IntPtr, int>)v[4])(device), valid = 0;
        UI_Composition_Compositor.FrameStatistics s = default;
        int frames = ((delegate* unmanaged[Stdcall]<IntPtr, UI_Composition_Compositor.FrameStatistics*, int>)v[5])(device, &s);
        int state = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)v[26])(device, &valid);
        IntPtr visual = 1, surface = 1;
        int none = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)v[7])(device, &visual);
        int none5 = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int, int, IntPtr*, int>)v[8])(device, 1, 1, 87, 1, &surface);
        Check(commit == 0 && wait == 0 && frames == 0 && s.TimeFrequency > 0 && s.NextEstimatedFrameTime > s.LastFrameTime && state == 0 && valid == 1
              && none == unchecked((int)0x80004001) && none5 == none && visual == IntPtr.Zero && surface == IntPtr.Zero,
              $"the device: commit {commit:x8}, wait {wait:x8}, statistics {frames:x8}, state {state:x8} {valid}, a visual {none:x8}, a surface {none5:x8}");
        hr = Ccw.QueryInterface(device, Iids.UI_Composition_ICompositor, out var back);
        Check(hr == 0 && back == abi, $"and back to the Compositor: {hr:x8}, the same {back == abi}");
        if (hr == 0) Ccw.ComRelease(back);
        Ccw.ComRelease(device);
        Ccw.ComRelease(abi);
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

    /* typed into a mathematics document, and the MathML Windows 11 gives for it (without the mml: prefix and the root) */
    static readonly (string Typed, string MathML)[] mathematics =
    [
        ("√(x)", "<msqrt><mi>x</mi></msqrt>"),
        ("√(xy)", "<msqrt><mrow><mi>x</mi><mi>y</mi></mrow></msqrt>"),
        ("√(xy^2)", "<msqrt><mrow><mi>x</mi><msup><mi>y</mi><mn>2</mn></msup></mrow></msqrt>"),
        ("√(2xy)", "<msqrt><mrow><mn>2</mn><mi>x</mi><mi>y</mi></mrow></msqrt>"),
        ("√(x^ab)", "<msqrt><mrow><msup><mi>x</mi><mrow><mi>a</mi><mi>b</mi></mrow></msup></mrow></msqrt>"),
        ("√(x^2x)", "<msqrt><mrow><msup><mi>x</mi><mrow><mn>2</mn><mi>x</mi></mrow></msup></mrow></msqrt>"),
        ("√(x^2)", "<msqrt><mrow><msup><mi>x</mi><mn>2</mn></msup></mrow></msqrt>"),
        ("√(sin(x))", "<msqrt><mrow><mrow><mrow><mi>sin</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
        ("√(sin x)", "<msqrt><mrow><mrow><mrow><mi>sin</mi></mrow><mo>&#x2061;</mo><mi>x</mi></mrow></mrow></msqrt>"),
        ("√(sinx)", "<msqrt><mrow><mi>s</mi><mi>i</mi><mi>n</mi><mi>x</mi></mrow></msqrt>"),
        ("√(xsin(x))", "<msqrt><mrow><mi>x</mi><mi>s</mi><mi>i</mi><mi>n</mi><mfenced><mi>x</mi></mfenced></mrow></msqrt>"),
        ("√(log(x))", "<msqrt><mrow><mrow><mrow><mi>log</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
        ("√(abs(x))", "<msqrt><mrow><mi>a</mi><mi>b</mi><mi>s</mi><mfenced><mi>x</mi></mfenced></mrow></msqrt>"),
        ("√(12.5x)", "<msqrt><mrow><mn>12</mn><mo>.</mo><mn>5</mn><mi>x</mi></mrow></msqrt>"),
        ("√(x^2.5)", "<msqrt><mrow><msup><mi>x</mi><mrow><mn>2</mn><mo>.</mo><mn>5</mn></mrow></msup></mrow></msqrt>"),
        ("√(theta)", "<msqrt><mrow><mi>t</mi><mi>h</mi><mi>e</mi><mi>t</mi><mi>a</mi></mrow></msqrt>"),
        ("√(h^2)", "<msqrt><mrow><msup><mi>h</mi><mn>2</mn></msup></mrow></msqrt>"),
        ("√(X^2)", "<msqrt><mrow><msup><mi>X</mi><mn>2</mn></msup></mrow></msqrt>"),
        ("√(a/b)", "<msqrt><mrow><mfrac><mi>a</mi><mi>b</mi></mfrac></mrow></msqrt>"),
        ("√(ab/cd)", "<msqrt><mrow><mfrac><mrow><mi>a</mi><mi>b</mi></mrow><mrow><mi>c</mi><mi>d</mi></mrow></mfrac></mrow></msqrt>"),
        ("√(y=x^2+1)", "<msqrt><mrow><mi>y</mi><mo>=</mo><msup><mi>x</mi><mn>2</mn></msup><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(√xy)", "<msqrt><mrow><msqrt><mrow><mi>x</mi><mi>y</mi></mrow></msqrt></mrow></msqrt>"),
        ("√(|x|)", "<msqrt><mrow><mfenced open=\"|\" close=\"|\"><mi>x</mi></mfenced></mrow></msqrt>"),
        ("√(cosh(x))", "<msqrt><mrow><mrow><mrow><mi>cosh</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
        ("√(x^sin(x))", "<msqrt><mrow><msup><mi>x</mi><mrow><mrow><mrow><mi>sin</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msup></mrow></msqrt>"),
        ("√(sin(x)/x)", "<msqrt><mrow><mfrac><mrow><mrow><mrow><mi>sin</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow><mi>x</mi></mfrac></mrow></msqrt>"),
        ("√(2sin(x)cos(x))", "<msqrt><mrow><mn>2</mn><mrow><mrow><mi>sin</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow><mrow><mrow><mi>cos</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
        ("√(sin^-1 (x))", "<msqrt><mrow><mrow><mrow><msup><mrow><mi>sin</mi></mrow><mrow><mo>&#x2212;</mo><mn>1</mn></mrow></msup></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
        ("√(x+1)", "<msqrt><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(x^2+1)", "<msqrt><mrow><msup><mi>x</mi><mn>2</mn></msup><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(2x^2)", "<msqrt><mrow><mn>2</mn><msup><mi>x</mi><mn>2</mn></msup></mrow></msqrt>"),
        ("√(2x+1)", "<msqrt><mrow><mn>2</mn><mi>x</mi><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(x*2)", "<msqrt><mrow><mi>x</mi><mo>&#x2217;</mo><mn>2</mn></mrow></msqrt>"),
        ("√(x-1)", "<msqrt><mrow><mi>x</mi><mo>&#x2212;</mo><mn>1</mn></mrow></msqrt>"),
        ("√(-x)", "<msqrt><mrow><mo>&#x2212;</mo><mi>x</mi></mrow></msqrt>"),
        ("√(-x^2)", "<msqrt><mrow><mo>&#x2212;</mo><msup><mi>x</mi><mn>2</mn></msup></mrow></msqrt>"),
        ("√(x^2y)", "<msqrt><mrow><msup><mi>x</mi><mrow><mn>2</mn><mi>y</mi></mrow></msup></mrow></msqrt>"),
        ("√(x^10y)", "<msqrt><mrow><msup><mi>x</mi><mrow><mn>10</mn><mi>y</mi></mrow></msup></mrow></msqrt>"),
        ("√(x^2a)", "<msqrt><mrow><msup><mi>x</mi><mrow><mn>2</mn><mi>a</mi></mrow></msup></mrow></msqrt>"),
        ("√(x^-x)", "<msqrt><mrow><msup><mi>x</mi><mrow><mo>&#x2212;</mo><mi>x</mi></mrow></msup></mrow></msqrt>"),
        ("√(x^+1)", "<msqrt><mrow><msup><mi>x</mi><mrow><mo>+</mo><mn>1</mn></mrow></msup></mrow></msqrt>"),
        ("√(1/x+2)", "<msqrt><mrow><mfrac><mn>1</mn><mi>x</mi></mfrac><mo>+</mo><mn>2</mn></mrow></msqrt>"),
        ("√(2+1/x)", "<msqrt><mrow><mn>2</mn><mo>+</mo><mfrac><mn>1</mn><mi>x</mi></mfrac></mrow></msqrt>"),
        ("√(2x/3y)", "<msqrt><mrow><mfrac><mrow><mn>2</mn><mi>x</mi></mrow><mrow><mn>3</mn><mi>y</mi></mrow></mfrac></mrow></msqrt>"),
        ("√(2(x+1)/3)", "<msqrt><mrow><mfrac><mrow><mn>2</mn><mfenced><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow></mfenced></mrow><mn>3</mn></mfrac></mrow></msqrt>"),
        ("√((x+1)(x-1)/2)", "<msqrt><mrow><mfrac><mrow><mfenced><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow></mfenced><mfenced><mrow><mi>x</mi><mo>&#x2212;</mo><mn>1</mn></mrow></mfenced></mrow><mn>2</mn></mfrac></mrow></msqrt>"),
        ("√(1/2/3)", "<msqrt><mrow><mfrac><mrow><mfrac><mn>1</mn><mn>2</mn></mfrac></mrow><mn>3</mn></mfrac></mrow></msqrt>"),
        ("√(x/2^3)", "<msqrt><mrow><mfrac><mi>x</mi><mrow><msup><mn>2</mn><mn>3</mn></msup></mrow></mfrac></mrow></msqrt>"),
        ("√(1/-x)", "<msqrt><mrow><mfrac><mn>1</mn><mrow><mo>&#x2212;</mo><mi>x</mi></mrow></mfrac></mrow></msqrt>"),
        ("√(y=x^2)", "<msqrt><mrow><mi>y</mi><mo>=</mo><msup><mi>x</mi><mn>2</mn></msup></mrow></msqrt>"),
        ("√(y=2x+1)", "<msqrt><mrow><mi>y</mi><mo>=</mo><mn>2</mn><mi>x</mi><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(x>2)", "<msqrt><mrow><mi>x</mi><mo>&#x3E;</mo><mn>2</mn></mrow></msqrt>"),
        ("√(x<2)", "<msqrt><mrow><mi>x</mi><mo>&#x3C;</mo><mn>2</mn></mrow></msqrt>"),
        ("√(x>=2)", "<msqrt><mrow><mi>x</mi><mo>&#x3E;</mo><mo>=</mo><mn>2</mn></mrow></msqrt>"),
        ("√(x<=2)", "<msqrt><mrow><mi>x</mi><mo>&#x3C;</mo><mo>=</mo><mn>2</mn></mrow></msqrt>"),
        ("√(y=1/x)", "<msqrt><mrow><mi>y</mi><mo>=</mo><mfrac><mn>1</mn><mi>x</mi></mfrac></mrow></msqrt>"),
        ("√(2(x+1))", "<msqrt><mrow><mn>2</mn><mfenced><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow></mfenced></mrow></msqrt>"),
        ("√((x))", "<msqrt><mrow><mfenced><mi>x</mi></mfenced></mrow></msqrt>"),
        ("√((x+1)^2+3)", "<msqrt><mrow><msup><mrow><mfenced><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow></mfenced></mrow><mn>2</mn></msup><mo>+</mo><mn>3</mn></mrow></msqrt>"),
        ("√(x_1^2)", "<msqrt><mrow><msubsup><mi>x</mi><mn>1</mn><mn>2</mn></msubsup></mrow></msqrt>"),
        ("√(x^2_1)", "<msqrt><mrow><msubsup><mi>x</mi><mn>1</mn><mn>2</mn></msubsup></mrow></msqrt>"),
        ("√(|x-1|)", "<msqrt><mrow><mfenced open=\"|\" close=\"|\"><mrow><mi>x</mi><mo>&#x2212;</mo><mn>1</mn></mrow></mfenced></mrow></msqrt>"),
        ("√(|x|+1)", "<msqrt><mrow><mfenced open=\"|\" close=\"|\"><mi>x</mi></mfenced><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(√(x)+1)", "<msqrt><mrow><msqrt><mi>x</mi></msqrt><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(√(x+1)^2)", "<msqrt><mrow><msqrt><mrow><msup><mrow><mfenced><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow></mfenced></mrow><mn>2</mn></msup></mrow></msqrt></mrow></msqrt>"),
        ("√(√x+1)", "<msqrt><mrow><msqrt><mi>x</mi></msqrt><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(3√x)", "<msqrt><mrow><mn>3</mn><msqrt><mi>x</mi></msqrt></mrow></msqrt>"),
        ("√(πx)", "<msqrt><mrow><mi>&#x3C0;</mi><mi>x</mi></mrow></msqrt>"),
        ("√(2π)", "<msqrt><mrow><mn>2</mn><mi>&#x3C0;</mi></mrow></msqrt>"),
        ("√(e^x+1)", "<msqrt><mrow><msup><mi>e</mi><mi>x</mi></msup><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(e^(2x))", "<msqrt><mrow><msup><mi>e</mi><mrow><mn>2</mn><mi>x</mi></mrow></msup></mrow></msqrt>"),
        ("√(x!)", "<msqrt><mrow><mi>x</mi><mo>!</mo></mrow></msqrt>"),
        ("√(x×2)", "<msqrt><mrow><mi>x</mi><mo>&#xD7;</mo><mn>2</mn></mrow></msqrt>"),
        ("√(x÷2)", "<msqrt><mrow><mi>x</mi><mi>&#xF7;</mi><mn>2</mn></mrow></msqrt>"),
        ("√(x^)", "<msqrt><mrow><msup><mi>x</mi><mrow/></msup></mrow></msqrt>"),
        ("√(x+)", "<msqrt><mrow><mi>x</mi><mo>+</mo></mrow></msqrt>"),
        ("√(1/)", "<msqrt><mrow><mfrac><mn>1</mn><mrow/></mfrac></mrow></msqrt>"),
        ("√([x])", "<msqrt><mrow><mfenced open=\"[\" close=\"]\"><mi>x</mi></mfenced></mrow></msqrt>"),
        ("√({x})", "<msqrt><mrow><mfenced open=\"{\" close=\"}\"><mi>x</mi></mfenced></mrow></msqrt>"),
        ("√(x,y)", "<msqrt><mrow><mi>x</mi><mo>,</mo><mi>y</mi></mrow></msqrt>"),
        ("√(x^(1/2))", "<msqrt><mrow><msup><mi>x</mi><mrow><mfrac><mn>1</mn><mn>2</mn></mfrac></mrow></msup></mrow></msqrt>"),
        ("√(x^(-1))", "<msqrt><mrow><msup><mi>x</mi><mrow><mo>&#x2212;</mo><mn>1</mn></mrow></msup></mrow></msqrt>"),
        ("√(((x+1))^2)", "<msqrt><mrow><msup><mrow><mfenced><mrow><mfenced><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow></mfenced></mrow></mfenced></mrow><mn>2</mn></msup></mrow></msqrt>"),
        ("√((x+1)/2+3)", "<msqrt><mrow><mfrac><mrow><mi>x</mi><mo>+</mo><mn>1</mn></mrow><mn>2</mn></mfrac><mo>+</mo><mn>3</mn></mrow></msqrt>"),
        ("√(1,000)", "<msqrt><mrow><mn>1</mn><mo>,</mo><mn>000</mn></mrow></msqrt>"),
        ("√(x^2=y)", "<msqrt><mrow><msup><mi>x</mi><mn>2</mn></msup><mo>=</mo><mi>y</mi></mrow></msqrt>"),
        ("√(x²)", "<msqrt><mrow><msup><mi>x</mi><mn>2</mn></msup></mrow></msqrt>"),
        ("√(−x)", "<msqrt><mrow><mo>&#x2212;</mo><mi>x</mi></mrow></msqrt>"),
        ("√(x^−2)", "<msqrt><mrow><msup><mi>x</mi><mrow><mo>&#x2212;</mo><mn>2</mn></mrow></msup></mrow></msqrt>"),
        ("√(2sin(x)+1)", "<msqrt><mrow><mn>2</mn><mrow><mrow><mi>sin</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow><mo>+</mo><mn>1</mn></mrow></msqrt>"),
        ("√(sin(x)^2)", "<msqrt><mrow><msup><mrow><mrow><mrow><mi>sin</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow><mn>2</mn></msup></mrow></msqrt>"),
        ("√(sin^2 (x))", "<msqrt><mrow><mrow><mrow><msup><mrow><mi>sin</mi></mrow><mn>2</mn></msup></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
        ("√(sin 2x)", "<msqrt><mrow><mrow><mrow><mi>sin</mi></mrow><mo>&#x2061;</mo><mrow><mn>2</mn><mi>x</mi></mrow></mrow></mrow></msqrt>"),
        ("√(cos(2x+1)/2)", "<msqrt><mrow><mfrac><mrow><mrow><mrow><mi>cos</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mrow><mn>2</mn><mi>x</mi><mo>+</mo><mn>1</mn></mrow></mfenced></mrow></mrow></mrow><mn>2</mn></mfrac></mrow></msqrt>"),
        ("√(ln(x))", "<msqrt><mrow><mrow><mrow><mi>ln</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
        ("√(tan(x)+cos(x))", "<msqrt><mrow><mrow><mrow><mi>tan</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow><mo>+</mo><mrow><mrow><mi>cos</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
        ("√(asin(x))", "<msqrt><mrow><mrow><mrow><mi>asin</mi></mrow><mo>&#x2061;</mo><mrow><mfenced><mi>x</mi></mfenced></mrow></mrow></mrow></msqrt>"),
    ];

    /* typed mathematics has the automatic colour, the box's Foreground, not Uno's black */
    /* BXAML-46 (review P4): the handler that marks a Tab XAML took handled registers on a CoreWindow's dispatcher (the
       handler's IID and ICoreAcceleratorKeys' add slot); without it TabFirst sends nothing to the CoreWindow */
    [System.Runtime.InteropServices.DllImport("shlwapi.dll")] static extern unsafe IntPtr SHCreateMemStream(byte* data, uint size);
    [System.Runtime.InteropServices.DllImport("shcore.dll")] static extern unsafe int CreateRandomAccessStreamOverStream(IntPtr stream, int options, Guid* iid, IntPtr* result);

    /* a time written in XAML is a number of seconds for the application, one that it put in itself is what it was */
    static unsafe void TimesInResources()
    {
        var d = (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load("<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<Duration x:Key='a'>0:0:0.3</Duration><Duration x:Key='b'>Automatic</Duration><Duration x:Key='c'>Forever</Duration><Thickness x:Key='e'>1</Thickness></ResourceDictionary>");
        const string any = "cinterface(IInspectable)";
        IntPtr p = Ccw.Get(Shim.For(d), PInterface.Iid($"pinterface({{3c2925fe-8519-45c1-aa79-197b6718c1c1}};{any};{any})"));
        object? Get(string key)
        {
            IntPtr k = Boxing.BoxObject(key), v = IntPtr.Zero;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)p)[6])(p, k, &v);
            var o = hr < 0 ? null : Boxing.UnboxObject(v);
            if (v != IntPtr.Zero) Ccw.ComRelease(v);
            Ccw.ComRelease(k);
            return o;
        }
        IntPtr name = Boxing.BoxObject("own"), time = Boxing.BoxObject(new Mux.Duration(TimeSpan.FromSeconds(2)));
        byte replaced;
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, byte*, int>)(*(IntPtr**)p)[10])(p, name, time, &replaced);
        object? a = Get("a"), b = Get("b"), c = Get("c"), e = Get("e"), own = Get("own");
        Check(a is 0.3 && b is "Automatic" && c is "Forever" && e is Mux.Thickness && own is Mux.Duration { TimeSpan.TotalSeconds: 2 } && d["a"] is Mux.Duration,
              $"times in resources, as the application gets them: {a}, {b}, {c}, {e}, {own}; Uno keeps {d["a"]?.GetType().Name}");
        Ccw.ComRelease(name);
        Ccw.ComRelease(time);
        Ccw.ComRelease(p);
    }

    /* a picture in a native IRandomAccessStream: BitmapImage.SetSource and SetSourceAsync, as the application calls them */
    static unsafe void StreamPictures()
    {
        /* a BMP of 3 x 2 pixels with 24 bits */
        var bmp = new byte[54 + 2 * 12];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M'; bmp[2] = (byte)bmp.Length; bmp[10] = 54; bmp[14] = 40; bmp[18] = 3; bmp[22] = 2; bmp[26] = 1; bmp[28] = 24; bmp[34] = 24;
        for (int i = 54; i < bmp.Length; i++) bmp[i] = 0x80;
        foreach (var asynchronous in new[] { false, true })
        {
            var image = new Mux.Media.Imaging.BitmapImage();
            /* something shows it before it has its picture */
            int opened = 0;
            image.ImageOpened += (_, _) => opened++;
            using var viewer = image.Subscribe(_ => { });
            IntPtr native = Ccw.Get(Shim.For(image), Iids.UI_Xaml_Media_Imaging_IBitmapSource), stream, source = IntPtr.Zero, action = IntPtr.Zero;
            fixed (byte* data = bmp) stream = SHCreateMemStream(data, (uint)bmp.Length);
            var iid = new Guid("905a0fe1-bc53-11df-8c49-001e4fc686da");
            int hr = CreateRandomAccessStreamOverStream(stream, 0, &iid, &source), status = -1;
            if (hr >= 0) hr = asynchronous ? UI_Xaml_Media_Imaging_IBitmapSource_Call.SetSourceAsync(native, source, &action) : UI_Xaml_Media_Imaging_IBitmapSource_Call.SetSource(native, source);
            if (action != IntPtr.Zero && Ccw.QueryInterface(action, new Guid("00000036-0000-0000-c000-000000000046"), out var info) >= 0)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)info)[7])(info, &status);
                Ccw.ComRelease(info);
            }
            Check(hr == 0 && image.PixelWidth == 3 && image.PixelHeight == 2 && status == (asynchronous ? 1 : -1),
                  $"a picture from a native stream, {(asynchronous ? "SetSourceAsync" : "SetSource")}: {hr:x8}, {image.PixelWidth}x{image.PixelHeight}, action {status}");
            for (int i = 0; i < 100 && opened == 0; i++) Thread.Sleep(20);
            Check(opened == 1, $"a picture that is shown before it has its stream is opened: {opened} times");
            if (action != IntPtr.Zero) Ccw.ComRelease(action);
            if (source != IntPtr.Zero) Ccw.ComRelease(source);
            Ccw.ComRelease(stream);
            if (!asynchronous) SurfaceFromStream(bmp);
            hr = UI_Xaml_Media_Imaging_IBitmapSource_Call.SetSource(native, IntPtr.Zero);
            Check(hr < 0, $"no stream at all is an error: {hr:x8}");
            Ccw.ComRelease(native);
        }
    }

    /* a stream that gives nothing before Go */
    sealed class LateStream(byte[] data) : MemoryStream(data)
    {
        public readonly ManualResetEventSlim Go = new();
        public override int Read(byte[] buffer, int offset, int count) { Go.Wait(); return base.Read(buffer, offset, count); }
        public override int Read(Span<byte> buffer) { Go.Wait(); return base.Read(buffer); }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => Task.Run(() => Read(buffer, offset, count), token);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => new(Task.Run(() => Read(buffer.Span), token));
    }

    /* the same picture for LoadedImageSurface.StartLoadFromStream, with and without a largest size */
    static unsafe void SurfaceFromStream(byte[] bmp)
    {
        var factory = (IUI_Xaml_Media_ILoadedImageSurfaceStatics_Abi)new UI_Xaml_Media_LoadedImageSurface_Factory();
        foreach (var sized in new[] { false, true })
        {
            IntPtr stream, source = IntPtr.Zero, surface = IntPtr.Zero;
            fixed (byte* data = bmp) stream = SHCreateMemStream(data, (uint)bmp.Length);
            var iid = new Guid("905a0fe1-bc53-11df-8c49-001e4fc686da");
            int hr = CreateRandomAccessStreamOverStream(stream, 0, &iid, &source);
            if (hr >= 0) hr = sized ? factory.StartLoadFromStreamWithSize(source, new Foundation_Size { Width = 6, Height = 4 }, &surface) : factory.StartLoadFromStream(source, &surface);
            var uno = surface == IntPtr.Zero ? null : Shim.UnoOf(surface) as Mux.Media.LoadedImageSurface;
            for (int i = 0; i < 100 && uno is { DecodedSize.Width: 0 }; i++) Thread.Sleep(20);
            Check(hr == 0 && uno?.DecodedSize is { } size && size.Width == (sized ? 6 : 3) && size.Height == (sized ? 4 : 2),
                  $"a surface from a native stream{(sized ? " with a size" : "")}: {hr:x8}, {uno?.DecodedSize}");
            if (surface != IntPtr.Zero) Ccw.ComRelease(surface);
            if (source != IntPtr.Zero) Ccw.ComRelease(source);
            Ccw.ComRelease(stream);
        }
        /* a brush that has the surface before the picture is there gets it again when it is */
        using var late = new LateStream(bmp);
        var waiting = Mux.Media.LoadedImageSurface.StartLoadFromStream(late.AsRandomAccessStream());
        IntPtr given = Boxing.BoxAs(waiting, Iids.UI_Xaml_Media_ILoadedImageSurface), compositor = Boxing.BoxAs(Mux.Hosting.ElementCompositionPreview.GetElementVisual(new Mux.Controls.Grid()).Compositor,
            Iids.UI_Composition_ICompositor), made = IntPtr.Zero, second = IntPtr.Zero;
        int before = LoadedSurfaces.Shown, made1 = UI_Composition_ICompositor_Call.CreateSurfaceBrushWithSurface(compositor, given, &made), made2 = UI_Composition_ICompositor_Call.CreateSurfaceBrush(compositor, &second);
        if (made2 == 0) made2 = UI_Composition_ICompositionSurfaceBrush_Call.put_Surface(second, given);
        int early = LoadedSurfaces.Shown - before;
        late.Go.Set();
        /* the surface tells it on the dispatcher, whose queue nobody runs in this test */
        var run = Type.GetType("Uno.UI.Dispatching.NativeDispatcher, Uno.UI.Dispatching", true)!.GetMethod("DispatchItems", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        for (int i = 0; i < 100 && LoadedSurfaces.Shown - before < 2; i++)
        {
            Thread.Sleep(20);
            /* one job for each call, and those of the tests before are in front */
            for (int job = 0; job < 5000 && waiting.DecodedSize.Width > 0 && LoadedSurfaces.Shown - before < 2; job++) run.Invoke(null, null);
        }
        Check(made1 == 0 && made2 == 0 && early == 0 && LoadedSurfaces.Shown - before == 2 && (Shim.UnoOf(made) as Microsoft.UI.Composition.CompositionSurfaceBrush)?.Surface == waiting,
              $"brushes over a surface that is still loading get it again: {made1:x8} {made2:x8}, before {early}, after {LoadedSurfaces.Shown - before}, picture {waiting.DecodedSize}, {late.Position} read");
        foreach (var p in new[] { given, compositor, made, second }) if (p != IntPtr.Zero) Ccw.ComRelease(p);
        IntPtr none;
        Check(factory.StartLoadFromStream(IntPtr.Zero, &none) < 0 && none == IntPtr.Zero, "a surface without a stream is an error");
    }

    static void AcceleratorHook()
    {
        if (Islands.CoreWindow != IntPtr.Zero)
        {
            /* Wine's windows.ui: its hidden CoreWindow for this thread */
            int real = CoreWindowHost.HookAccelerator(Islands.CoreWindow);
            Check(real >= 0, $"the accelerator handler for Tab registers on the CoreWindow's dispatcher: {real:x8}");
            return;
        }
        /* elsewhere (Windows has no CoreWindow for this thread): a stand-in object that is the CoreWindow
           (get_Dispatcher, slot 9) and its dispatcher (ICoreAcceleratorKeys.add_AcceleratorKeyActivated, slot 6), whose
           add asks the handler for the TypedEventHandler<CoreDispatcher, AcceleratorKeyEventArgs> IID */
        var vtbl = (IntPtr*)System.Runtime.InteropServices.NativeMemory.AllocZeroed(10, (nuint)sizeof(IntPtr));
        vtbl[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&FakeQueryInterface;
        vtbl[1] = vtbl[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&FakeReference;
        for (int k = 3; k < 10; k++) vtbl[k] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&FakeNotImplemented;
        vtbl[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)&FakeAddAccelerator;
        vtbl[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&FakeGetDispatcher;
        var fake = (IntPtr*)System.Runtime.InteropServices.NativeMemory.Alloc((nuint)sizeof(IntPtr));
        *fake = (IntPtr)vtbl;
        int hr = CoreWindowHost.HookAccelerator((IntPtr)fake);
        Check(hr >= 0 && fakeAdded && fakeHandlerAnswers,
            $"the accelerator handler for Tab registers through get_Dispatcher and add_AcceleratorKeyActivated, its handler " +
            $"answering the pinterface IID (stand-in CoreWindow): {hr:x8}, added {fakeAdded}, handler answers {fakeHandlerAnswers}");
        /* the stand-in stays allocated: the hook keeps nothing of it, but its handler is not removed */
    }
    static bool fakeAdded, fakeHandlerAnswers;
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static int FakeQueryInterface(IntPtr self, Guid* iid, IntPtr* result) { *result = self; return 0; }
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static uint FakeReference(IntPtr self) => 1;
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static int FakeNotImplemented(IntPtr self) => unchecked((int)0x80004001);
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static int FakeGetDispatcher(IntPtr self, IntPtr* result) { *result = self; return 0; }
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvStdcall) })]
    static int FakeAddAccelerator(IntPtr self, IntPtr handler, long* token)
    {
        fakeAdded = true;
        if (Ccw.QueryInterface(handler, CoreWindowHost.IID_AcceleratorKeyHandler, out var h) >= 0) { fakeHandlerAnswers = true; Ccw.ComRelease(h); }
        *token = 1;
        return 0;
    }

    static void TypedMathematicsColor()
    {
        var white = Windows.UI.Color.FromArgb(255, 250, 250, 250);
        var box = new Mux.Controls.RichEditBox { Foreground = new Mux.Media.SolidColorBrush(white) };
        var host = new Mux.Controls.Grid();
        host.Children.Add(box);
        var abi = Ccw.Get(Shim.For(box.TextDocument));
        int hr = Ccw.QueryInterface(abi, Iids.UI_Text_ITextDocument4, out var document);
        Ccw.ComRelease(abi);
        if (hr == 0) hr = UI_Text_ITextDocument4_Call.SetMathMode(document, 1);
        Check(hr == 0, $"SetMathMode: {hr:x8}");
        foreach (var typed in new[] { "x^2", "x^2 ", "1/2 " })
        {
            box.TextDocument.SetText(Microsoft.UI.Text.TextSetOptions.None, "");
            foreach (var c in typed) box.TextDocument.Selection.TypeText(c.ToString());
            var color = box.TextDocument.GetRange(0, 1).CharacterFormat.ForegroundColor;
            Check(color == Microsoft.UI.Text.TextConstants.AutoColor, $"the colour of typed mathematics is automatic, '{typed}': {color}");
        }
    }

    /* a visual state setter in a template whose target is a named transform of an element */
    static void TemplateSetterTargets()
    {
        const string xaml = """
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ContentControl">
                <Grid x:Name="Root">
                    <VisualStateManager.VisualStateGroups>
                        <VisualStateGroup x:Name="States">
                            <VisualState x:Name="Off"/>
                            <VisualState x:Name="On">
                                <VisualState.Setters>
                                    <Setter Target="Move.X" Value="32"/>
                                    <Setter Target="Second.Y" Value="7"/>
                                    <Setter Target="Ink.Opacity" Value="0.5"/>
                                    <Setter Target="Knob.Opacity" Value="0.25"/>
                                </VisualState.Setters>
                            </VisualState>
                        </VisualStateGroup>
                    </VisualStateManager.VisualStateGroups>
                    <Grid x:Name="Knob"><Grid.RenderTransform><TranslateTransform x:Name="Move"/></Grid.RenderTransform></Grid>
                    <Border><Border.RenderTransform><TransformGroup><ScaleTransform/><TranslateTransform x:Name="Second"/></TransformGroup></Border.RenderTransform>
                        <Border.Background><SolidColorBrush x:Name="Ink" Color="Red"/></Border.Background></Border>
                </Grid>
            </ControlTemplate>
            """;
        var element = System.Xml.Linq.XElement.Parse(xaml);
        SetterTargets.RewriteTemplates(element);
        var control = new Mux.Controls.ContentControl { Template = (Mux.Controls.ControlTemplate)Mux.Markup.XamlReader.Load(element.ToString()) };
        control.ApplyTemplate();
        var root = Mux.Media.VisualTreeHelper.GetChildrenCount(control) > 0 ? Mux.Media.VisualTreeHelper.GetChild(control, 0) as Mux.Controls.Grid : null;
        Check(root != null, "the template is built");
        if (root == null) return;
        var knob = (Mux.Controls.Grid)root.Children[0];
        var border = (Mux.Controls.Border)root.Children[1];
        double X() => ((Mux.Media.TranslateTransform)knob.RenderTransform).X;
        double Y() => ((Mux.Media.TranslateTransform)((Mux.Media.TransformGroup)border.RenderTransform).Children[1]).Y;
        Check(Mux.VisualStateManager.GoToState(control, "On", false), "the state On is entered");
        Check(X() == 32 && Y() == 7 && border.Background.Opacity == 0.5 && knob.Opacity == 0.25,
              $"template setters of transforms and brushes: {X()} {Y()} {border.Background.Opacity} {knob.Opacity}");
        Mux.VisualStateManager.GoToState(control, "Off", false);
        Check(X() == 0 && Y() == 0 && border.Background.Opacity == 1 && knob.Opacity == 1,
              $"and back: {X()} {Y()} {border.Background.Opacity} {knob.Opacity}");
    }

    /* an alias in a theme dictionary names the resource of the same theme, also when one dictionary calls the dark theme "Dark" and the
     * other "Default" (the bars of Media Player over a video); in a dictionary of its own and in the resources of a page */
    static void AliasesPerTheme()
    {
        const string ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
        static string Themes(string dark, string inDark, string inLight) =>
            $"<ResourceDictionary.ThemeDictionaries><ResourceDictionary x:Key='{dark}'>{inDark}</ResourceDictionary><ResourceDictionary x:Key='Light'>{inLight}</ResourceDictionary></ResourceDictionary.ThemeDictionaries>";
        static string Brush(int n) => $"<SolidColorBrush x:Key='WexThemed' Color='#FF0{n}0{n}0{n}'/>";
        const string alias = "<StaticResource x:Key='WexThemedAlias' ResourceKey='WexThemed'/>";
        static byte? Red(Mux.ResourceDictionary d, string theme) =>
            d.ThemeDictionaries.TryGetValue(theme, out var t) && ((Mux.ResourceDictionary)t).TryGetValue("WexThemedAlias", out var b) ? (b as Mux.Media.SolidColorBrush)?.Color.R : null;
        foreach (var (outer, inner) in new[] { ("Dark", "Default"), ("Default", "Dark"), ("Default", "Default") })
        {
            var e = System.Xml.Linq.XElement.Parse($"<ResourceDictionary {ns}><ResourceDictionary.MergedDictionaries><ResourceDictionary>{Themes(inner, Brush(2), Brush(1))}</ResourceDictionary>" +
                $"</ResourceDictionary.MergedDictionaries>{Themes(outer, alias, alias)}</ResourceDictionary>");
            var deferred = XbfLoader.TakeDeferred(e);
            var d = (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load(e.ToString());
            XbfLoader.ApplyDeferred(d, deferred);
            Check(Red(d, outer) == 2 && Red(d, "Light") == 1, $"an alias under {outer} of a resource under {inner}: {Red(d, outer)}, light {Red(d, "Light")}");
        }
        var added = (Mux.ResourceDictionary)Mux.Markup.XamlReader.Load($"<ResourceDictionary {ns}>{Themes("Default", Brush(2), Brush(1))}</ResourceDictionary>");
        Mux.Application.Current.Resources.MergedDictionaries.Add(added);
        try
        {
            var page = System.Xml.Linq.XElement.Parse($"<Grid {ns}><Grid.Resources><ResourceDictionary>{Themes("Dark", alias, alias)}</ResourceDictionary></Grid.Resources></Grid>");
            XbfLoader.AliasResources(page);
            var d = ((Mux.Controls.Grid)Mux.Markup.XamlReader.Load(page.ToString())).Resources;
            Check(Red(d, "Dark") == 2 && Red(d, "Light") == 1, $"an alias under Dark in the resources of a page: {Red(d, "Dark")}, light {Red(d, "Light")}");
        }
        finally { Mux.Application.Current.Resources.MergedDictionaries.Remove(added); }
    }

    /* a visual state setter in a template whose target is an item of a submenu (the speeds of Media Player), and the focus frame, which
     * is hidden before anything has the focus */
    static void TemplateSetterInSubmenu()
    {
        const string xaml = """
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ContentControl">
                <Grid x:Name="Root">
                    <VisualStateManager.VisualStateGroups>
                        <VisualStateGroup x:Name="States">
                            <VisualState x:Name="Slow"><VisualState.Setters><Setter Target="SlowItem.IsChecked" Value="True"/></VisualState.Setters></VisualState>
                            <VisualState x:Name="Fast"><VisualState.Setters><Setter Target="FastItem.IsChecked" Value="True"/></VisualState.Setters></VisualState>
                        </VisualStateGroup>
                    </VisualStateManager.VisualStateGroups>
                    <Button x:Name="More"><Button.Flyout><MenuFlyout><MenuFlyoutSubItem Text="Speed">
                        <ToggleMenuFlyoutItem x:Name="SlowItem" Text="Slow"/><ToggleMenuFlyoutItem x:Name="FastItem" Text="Fast"/>
                    </MenuFlyoutSubItem></MenuFlyout></Button.Flyout></Button>
                </Grid>
            </ControlTemplate>
            """;
        Mux.Controls.ContentControl Make()
        {
            var made = new Mux.Controls.ContentControl { Template = (Mux.Controls.ControlTemplate)Mux.Markup.XamlReader.Load(xaml) };
            made.ApplyTemplate();
            return made;
        }
        static string Marks(Mux.Controls.ContentControl c)
        {
            var root = (Mux.Controls.Grid)Mux.Media.VisualTreeHelper.GetChild(c, 0);
            var sub = (Mux.Controls.MenuFlyoutSubItem)((Mux.Controls.MenuFlyout)((Mux.Controls.Button)root.Children[0]).Flyout).Items[0];
            return string.Join(" ", sub.Items.Select(i => ((Mux.Controls.ToggleMenuFlyoutItem)i).IsChecked));
        }
        var first = Make();
        var second = Make();
        Mux.VisualStateManager.GoToState(first, "Slow", false);
        Check(Marks(first) == "True False" && Marks(second) == "False False", $"a state marks an item of a submenu, of its own control only: {Marks(first)}, {Marks(second)}");
        Mux.VisualStateManager.GoToState(first, "Fast", false);
        Check(Marks(first) == "False True", $"and the next state another one: {Marks(first)}");
        Check(new Uno.UI.Xaml.Controls.SystemFocusVisual().Visibility == Mux.Visibility.Collapsed, "the focus frame is hidden before anything has the focus");
    }

    /* theme dictionaries inside a template, and brushes there whose colour is bound to the templated parent (the rows of
     * the Calculator's equation list) */
    static void TemplateThemeResources()
    {
        const string xaml = """
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ContentControl">
                <Grid>
                    <Grid.Resources>
                        <ResourceDictionary>
                            <ResourceDictionary.ThemeDictionaries>
                                <ResourceDictionary x:Key="Default">
                                    <x:String x:Key="WexRowVisibility">Collapsed</x:String>
                                    <SolidColorBrush x:Key="WexRowPlain" Color="#FF102030"/>
                                    <SolidColorBrush x:Key="WexRowBound" Color="{Binding BorderBrush.Color, RelativeSource={RelativeSource TemplatedParent}}"/>
                                    <StaticResource x:Key="WexRowUnused" ResourceKey="TextControlBorderBrush"/>
                                </ResourceDictionary>
                                <ResourceDictionary x:Key="Light">
                                    <x:String x:Key="WexRowVisibility">Collapsed</x:String>
                                    <SolidColorBrush x:Key="WexRowPlain" Color="#FF102030"/>
                                    <SolidColorBrush x:Key="WexRowBound" Color="{Binding BorderBrush.Color, RelativeSource={RelativeSource TemplatedParent}}"/>
                                </ResourceDictionary>
                                <ResourceDictionary x:Key="HighContrast">
                                    <x:String x:Key="WexRowVisibility">Visible</x:String>
                                    <SolidColorBrush x:Key="WexRowPlain" Color="#FF405060"/>
                                    <SolidColorBrush x:Key="WexRowBound" Color="#FF405060"/>
                                </ResourceDictionary>
                            </ResourceDictionary.ThemeDictionaries>
                        </ResourceDictionary>
                    </Grid.Resources>
                    <VisualStateManager.VisualStateGroups>
                        <VisualStateGroup x:Name="States">
                            <VisualState x:Name="Off"/>
                            <VisualState x:Name="On">
                                <VisualState.Setters>
                                    <Setter Target="SetPlain.Background" Value="{ThemeResource WexRowPlain}"/>
                                    <Setter Target="SetBound.Background" Value="{ThemeResource WexRowBound}"/>
                                </VisualState.Setters>
                            </VisualState>
                        </VisualStateGroup>
                    </VisualStateManager.VisualStateGroups>
                    <Border Visibility="{ThemeResource WexRowVisibility}"/>
                    <Border Background="{ThemeResource WexRowPlain}"/>
                    <Border Background="{ThemeResource WexRowBound}"/>
                    <Border x:Name="SetPlain">
                        <Border.Resources>
                            <ResourceDictionary>
                                <ResourceDictionary.ThemeDictionaries>
                                    <ResourceDictionary x:Key="Default"><StaticResource x:Key="WexRowAlias" ResourceKey="WexRowPlain"/></ResourceDictionary>
                                    <ResourceDictionary x:Key="Light"><StaticResource x:Key="WexRowAlias" ResourceKey="WexRowPlain"/></ResourceDictionary>
                                </ResourceDictionary.ThemeDictionaries>
                            </ResourceDictionary>
                        </Border.Resources>
                        <Border Background="{ThemeResource WexRowAlias}"/>
                    </Border>
                    <Border x:Name="SetBound"/>
                    <ToggleButton>
                        <ToggleButton.Resources>
                            <ResourceDictionary>
                                <ResourceDictionary.ThemeDictionaries>
                                    <ResourceDictionary x:Key="Default">
                                        <SolidColorBrush x:Key="ToggleButtonBackground" Color="{Binding BorderBrush.Color, RelativeSource={RelativeSource TemplatedParent}}"/>
                                    </ResourceDictionary>
                                    <ResourceDictionary x:Key="Light">
                                        <SolidColorBrush x:Key="ToggleButtonBackground" Color="{Binding BorderBrush.Color, RelativeSource={RelativeSource TemplatedParent}}"/>
                                    </ResourceDictionary>
                                </ResourceDictionary.ThemeDictionaries>
                            </ResourceDictionary>
                        </ToggleButton.Resources>
                        <ToggleButton.Style>
                            <Style TargetType="ToggleButton"><Setter Property="Background" Value="{ThemeResource ToggleButtonBackground}"/></Style>
                        </ToggleButton.Style>
                    </ToggleButton>
                </Grid>
            </ControlTemplate>
            """;
        var element = System.Xml.Linq.XElement.Parse(xaml);
        TemplateBrushes.Rewrite(element, XbfLoader.shimNamespace);
        XbfLoader.AliasResources(element);
        var template = (Mux.Controls.ControlTemplate)Mux.Markup.XamlReader.Load(element.ToString());
        var host = new Mux.Controls.Grid();
        Mux.Controls.Grid? Build(Windows.UI.Color color, out Mux.Controls.ContentControl control)
        {
            control = new Mux.Controls.ContentControl { BorderBrush = new Mux.Media.SolidColorBrush(color), Template = template };
            host.Children.Add(control);
            control.ApplyTemplate();
            control.UpdateLayout();
            return Mux.Media.VisualTreeHelper.GetChildrenCount(control) > 0 ? Mux.Media.VisualTreeHelper.GetChild(control, 0) as Mux.Controls.Grid : null;
        }
        static string Color(Mux.UIElement e) =>
            ((e is Mux.Controls.Border b ? b.Background : ((Mux.Controls.Control)e).Background) as Mux.Media.SolidColorBrush)?.Color is { } c ? $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}" : "none";
        var red = Windows.UI.Color.FromArgb(255, 200, 10, 20);
        var blue = Windows.UI.Color.FromArgb(255, 10, 20, 200);
        var first = Build(red, out var one);
        var second = Build(blue, out var two);
        Check(first != null && second != null, "the row templates are built");
        if (first == null || second == null) return;
        Mux.VisualStateManager.GoToState(one, "On", false);
        Mux.VisualStateManager.GoToState(two, "On", false);
        Check(first.Children[0].Visibility == Mux.Visibility.Collapsed, $"a template's theme resource: {first.Children[0].Visibility}");
        Check(Color(first.Children[1]) == "#FF102030", $"a template's theme brush: {Color(first.Children[1])}");
        Check(Color(first.Children[3]) == "#FF102030", $"a template's theme brush in a setter: {Color(first.Children[3])}");
        var aliased = ((Mux.Controls.Border)first.Children[3]).Child;
        Check(Color(aliased) == "#FF102030", $"an alias of a brush of an outer dictionary of the template: {Color(aliased)}");
        foreach (var (i, what) in new[] { (2, "attribute"), (4, "state setter"), (5, "style setter") })
        {
            Check(Color(first.Children[i]) == "#FFC80A14", $"a brush bound to the templated parent, {what}: {Color(first.Children[i])}");
            Check(Color(second.Children[i]) == "#FF0A14C8", $"and in a second control: {Color(second.Children[i])}");
        }
        one.BorderBrush = new Mux.Media.SolidColorBrush(blue);
        Check(Color(first.Children[2]) == "#FF0A14C8", $"the bound brush follows: {Color(first.Children[2])}");
        host.Children.Remove(one);
        host.Children.Remove(two);
    }

    /* the completed operation of FocusManager.TryFocusAsync, which refuses an element outside any window */
    static void FocusOperations()
    {
        var factory = Ccw.Get(new UI_Xaml_Input_FocusManager_Factory());
        int hr = Ccw.QueryInterface(factory, Iids.UI_Xaml_Input_IFocusManagerStatics5, out var statics);
        Ccw.ComRelease(factory);
        Check(hr == 0, $"FocusManager's asynchronous methods: {hr:x8}");
        if (hr != 0) return;
        var button = Ccw.Get(Shim.For(new Mux.Controls.Button()));
        IntPtr none = IntPtr.Zero;
        hr = UI_Xaml_Input_IFocusManagerStatics5_Call.TryFocusAsync(statics, button, 3, &none);
        Check(hr < 0 && none == IntPtr.Zero, $"TryFocusAsync of an element outside any window: {hr:x8}");
        hr = UI_Xaml_Input_IFocusManagerStatics5_Call.TryFocusAsync(statics, IntPtr.Zero, 3, &none);
        Check(hr == unchecked((int)0x80070057) && none == IntPtr.Zero, $"TryFocusAsync without an element: {hr:x8}");
        Ccw.ComRelease(button);
        Ccw.ComRelease(statics);

        foreach (var moved in new[] { true, false })
        {
            var operation = Ccw.Get(new FocusOperation(moved), FocusOperation.Iid);
            int status = -1;
            hr = Ccw.QueryInterface(operation, new Guid("00000036-0000-0000-c000-000000000046"), out var info);
            if (hr == 0)
            {
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)info)[7])(info, &status);
                Ccw.ComRelease(info);
            }
            Check(hr == 0 && status == 1, $"a focus operation has completed: {hr:x8}, {status}");
            IntPtr result = IntPtr.Zero;
            byte succeeded = 2;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)operation)[8])(operation, &result);
            if (hr == 0)
            {
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)result)[6])(result, &succeeded);
                Ccw.ComRelease(result);
            }
            Check(hr == 0 && succeeded == (moved ? 1 : 0), $"and its result: {hr:x8}, {succeeded}");
            Ccw.ComRelease(operation);
        }
    }

    static void TypedMathematics()
    {
        int good = 0;
        foreach (var (typed, expected) in mathematics)
        {
            var box = new Mux.Controls.RichEditBox();
            var host = new Mux.Controls.Grid();
            host.Children.Add(box);
            box.TextDocument.SetMathMode(Microsoft.UI.Text.RichEditMathMode.MathOnly);
            box.TextDocument.Selection.TypeText(typed);
            var abi = Ccw.Get(Shim.For(box.TextDocument));
            int hr = Ccw.QueryInterface(abi, Iids.UI_Text_ITextDocument4, out var document);
            Ccw.ComRelease(abi);
            IntPtr value = IntPtr.Zero;
            if (hr == 0) hr = UI_Text_ITextDocument4_Call.GetMath(document, &value);
            var math = hr == 0 ? HString.Read(value) ?? "" : "";
            var inner = math.Replace("mml:", "").Replace("<math xmlns:mml=\"http://www.w3.org/1998/Math/MathML\" display=\"block\">", "").Replace("</math>", "");
            if (inner == expected) good++;
            else Check(false, $"MathML of {typed}: {hr:x8} {inner}, Windows {expected}");
        }
        Check(good == mathematics.Length, $"MathML of typed mathematics as on Windows: {good} of {mathematics.Length}");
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

    [System.Runtime.InteropServices.DllImport("d2d1.dll")] static extern int D2D1CreateDevice(IntPtr dxgiDevice, IntPtr properties, IntPtr* device);

    /* with a Direct2D device, as Win2D gives it: BeginDraw hands out a device context, whose drawing is in the picture after EndDraw, at its place */
    static void SurfaceDrawnWithDirect2D()
    {
        var factory = (IUI_Xaml_Media_Imaging_ISurfaceImageSourceFactory_Abi)new UI_Xaml_Media_Imaging_SurfaceImageSource_Factory();
        IntPtr sis = IntPtr.Zero, inner = IntPtr.Zero, device = IntPtr.Zero, d2d = IntPtr.Zero, context = IntPtr.Zero, again = IntPtr.Zero;
        int hr = factory.CreateInstanceWithDimensionsAndOpacity(64, 32, 0, IntPtr.Zero, &inner, &sis);
        if (hr >= 0) hr = D3D11CreateDevice(IntPtr.Zero, 5 /* WARP */, IntPtr.Zero, 0x20 /* BGRA */, null, 0, 7, &device, null, null);
        if (hr >= 0 && (hr = Ccw.QueryInterface(device, new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c") /* IDXGIDevice */, out var dxgi)) >= 0)
        {
            hr = D2D1CreateDevice(dxgi, IntPtr.Zero, &d2d);
            Ccw.ComRelease(dxgi);
        }
        Check(hr == 0, $"a source and a Direct2D device: {hr:x8}");
        if (hr < 0) return;
        Ccw.QueryInterface(sis, new Guid("54298223-41e1-4a41-9c08-02e8256864a1"), out var native);
        var v = *(IntPtr**)native;
        var part = new RECT { Left = 8, Top = 4, Right = 24, Bottom = 20 };
        var iid = new Guid("e8f7fe7a-191c-466d-ad95-975678bda998");   /* ID2D1DeviceContext */
        POINT offset;
        int set = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)v[3])(native, d2d);
        int begin = ((delegate* unmanaged[Stdcall]<IntPtr, RECT*, Guid*, IntPtr*, POINT*, int>)v[4])(native, &part, &iid, &context, &offset);
        int twice = ((delegate* unmanaged[Stdcall]<IntPtr, RECT*, Guid*, IntPtr*, POINT*, int>)v[4])(native, &part, &iid, &again, &offset);
        int end = -1;
        uint inside = 0, outside = 1, corner = 0;
        if (begin >= 0)
        {
            var green = stackalloc float[4] { 0, 1, 0, 1 };
            ((delegate* unmanaged[Stdcall]<IntPtr, float*, void>)(*(IntPtr**)context)[47 /* Clear */])(context, green);
            Ccw.ComRelease(context);
            end = ((delegate* unmanaged[Stdcall]<IntPtr, int>)v[5])(native);
            var bytes = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(((Mux.Media.Imaging.WriteableBitmap)Shim.UnoOf(sis)!).PixelBuffer);
            uint At(int x, int y) => BitConverter.ToUInt32(bytes, (y * 64 + x) * 4);
            (inside, corner, outside) = (At(8, 4), At(23, 19), At(24, 20));
        }
        Check((set, begin, end) == (0, 0, 0) && twice == unchecked((int)0x8000000e) && inside == 0xff00ff00 && corner == inside && outside == 0,
              $"a source drawn with Direct2D: {set:x8} {begin:x8} {end:x8}, a second begin {twice:x8}, pixels {inside:x8} {corner:x8}, beside it {outside:x8}");
        foreach (var x in new[] { native, sis, inner, d2d, device }) if (x != IntPtr.Zero) Ccw.ComRelease(x);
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
    /* BXAML-43: an application activates XamlReader and loads an item template from a string, as the probe's sessions
     * biglistdelinner1000 and viewtiles do; Windows 10 runs both */
    static void ApplicationXamlReader()
    {
        IntPtr factory;
        int hr;
        fixed (char* n = "Windows.UI.Xaml.Markup.XamlReader")
            hr = ((delegate* unmanaged<char*, IntPtr*, int>)&XamlShim.Activation.GetActivationFactory)(n, &factory);
        Check(hr == 0 && factory != IntPtr.Zero, $"XamlReader is activatable: {hr:x8}");
        if (hr != 0) return;
        hr = Ccw.QueryInterface(factory, Iids.UI_Xaml_Markup_IXamlReaderStatics, out var statics);
        Ccw.ComRelease(factory);
        Check(hr == 0, $"XamlReader's statics: {hr:x8}");
        if (hr != 0) return;
        var xaml = HString.Create("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                                  "<Border Width='100' Height='100'><TextBlock Text='{Binding}' /></Border></DataTemplate>");
        IntPtr result = IntPtr.Zero;
        hr = UI_Xaml_Markup_IXamlReaderStatics_Call.Load(statics, xaml, &result);
        HString.Delete(xaml);
        var template = hr == 0 ? Boxing.Unbox(result) as Mux.DataTemplate : null;
        var content = template?.LoadContent() as Mux.Controls.Border;
        Check(hr == 0 && content is { Width: 100, Height: 100, Child: Mux.Controls.TextBlock },
              $"XamlReader.Load gives an item template: {hr:x8}, {template?.GetType().Name ?? "null"}, {content?.GetType().Name ?? "no content"}");
        if (result != IntPtr.Zero) Ccw.ComRelease(result);
        /* markup it cannot read: E_XAML_PARSE_FAILED, as on Windows, and no object */
        var broken = HString.Create("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Border>");
        IntPtr none = (IntPtr)1;
        hr = UI_Xaml_Markup_IXamlReaderStatics_Call.Load(statics, broken, &none);
        HString.Delete(broken);
        Check(hr == unchecked((int)0x802B000A) && none == IntPtr.Zero, $"XamlReader.Load of malformed markup: {hr:x8}");
        if (hr == 0 && none != IntPtr.Zero && none != (IntPtr)1) Ccw.ComRelease(none);
        Ccw.ComRelease(statics);
    }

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

/* a dictionary with a class of its own, for MergedClassOneByOne */
public class SelfTestDictionary : Mux.ResourceDictionary
{
    public SelfTestDictionary() { this["OfTheClass"] = "found"; }
}
