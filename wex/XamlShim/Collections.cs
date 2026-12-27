// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Values and collections across the ABI: boxing through the system's Windows.Foundation.PropertyValue (Wine's
// wintypes), and IVector<T>/IIterable<T>/IObservableVector<T> over a Uno collection (Panel.Children: T is UIElement;
// ItemsControl.Items: T is Object). Generic interfaces are not in the generated code: their IIDs come from their
// pinterface signatures and their vtables are written here.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public static unsafe class Boxing
{
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, Guid* iid, IntPtr* factory);

    static IntPtr statics;

    static IntPtr Statics()
    {
        if (statics != IntPtr.Zero) return statics;
        var name = HString.Create("Windows.Foundation.PropertyValue");
        var iid = Iids.Foundation_IPropertyValueStatics;
        IntPtr f;
        int hr = RoGetActivationFactory(name, &iid, &f);
        HString.Delete(name);
        Marshal.ThrowExceptionForHR(hr);
        return statics = f;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, VectorShim> objectLists = new();

    /* an AddRef'd IInspectable for a managed value: shims for framework objects, PropertyValue for the rest */
    /* a result of a declared object type (a UIElement, an interface): the pointer is that type's interface, as the caller
     * uses it without asking (C++/WinRT calls IUIElement members on the XamlRoot.Content it gets; the object's
     * IInspectable is the default interface of its own class, a Grid's IGrid). An object that does not answer for the
     * interface is handed out as before, and logged. */
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, Guid), bool> missingInterfaces = new();

    public static IntPtr BoxAs(object? value, Guid iid)
    {
        var p = Box(value);
        if (p == IntPtr.Zero) return p;
        if (Ccw.QueryInterface(p, iid, out var q) >= 0)
        {
            Ccw.ComRelease(p);
            return q;
        }
        /* a composition object (Uno's compositor) is never handed out under another interface's vtable: the caller
         * gets E_NOINTERFACE (InvalidCastException), logged, until the class is generated */
        if (value!.GetType().FullName?.StartsWith("Microsoft.UI.Composition.", StringComparison.Ordinal) == true)
        {
            Ccw.ComRelease(p);
            Ccw.Log($"BoxAs: composition {value.GetType().Name} does not answer for {iid}: E_NOINTERFACE");
            throw new InvalidCastException($"{value.GetType().Name} does not implement {iid}");
        }
        if (missingInterfaces.TryAdd((value.GetType(), iid), true))
            Ccw.Log($"BoxAs: {value.GetType().Name} does not answer for {iid}; handed out as its IInspectable");
        return p;
    }

    /* The application's object behind a string or a number it gave, by the .NET object (not its value): an equal value
     * elsewhere is another object. Released when the .NET object is gone. */
    static readonly ConditionalWeakTable<object, Origin> origins = new();

    sealed class Origin(IntPtr p)
    {
        public readonly IntPtr Pointer = p;
        ~Origin() { Ccw.ComRelease(Pointer); }
    }

    /* Unbox for a value the application may ask for again: BoxObject gives its own object back, as on Windows */
    public static object? UnboxObject(IntPtr p)
    {
        var value = Unbox(p);
        /* not the empty string: there is only one */
        if (value is string { Length: > 0 } or ValueType)
        {
            Ccw.ComAddRef(p);
            origins.AddOrUpdate(value, new Origin(p));
        }
        return value;
    }

    /* the application's object behind a value, AddRef'd, or zero */
    public static IntPtr OriginOf(object? value)
    {
        if (value == null || !origins.TryGetValue(value, out var origin)) return IntPtr.Zero;
        Ccw.ComAddRef(origin.Pointer);
        GC.KeepAlive(origin);
        return origin.Pointer;
    }

    static readonly Guid vectorOfObjects = PInterface.Iid("pinterface({913337e9-11a1-4345-a3a2-4e7f956e222d};cinterface(IInspectable))");

    /* a list for a property that promises an IVector<Object>, where the list's class has another default interface (ItemCollection) */
    internal static IntPtr VectorOfObjects(object? list)
    {
        var given = Box(list);
        if (given == IntPtr.Zero || Ccw.QueryInterface(given, vectorOfObjects, out var vector) < 0) return given;
        Ccw.ComRelease(given);
        return vector;
    }

    /* Box for a result that is an Object: never for an IReference<T> (AsReference) */
    public static IntPtr BoxObject(object? value) => OriginOf(value) is var p && p != IntPtr.Zero ? p : Box(value);

    public static IntPtr Box(object? value)
    {
        IntPtr result = IntPtr.Zero;
        /* the application's objects carried through Uno: the application's object itself */
        if (value is NativeObject o) { Ccw.ComAddRef(o.Pointer); return o.Pointer; }
        if (value is NativeCommand c) { Ccw.ComAddRef(c.Pointer); return c.Pointer; }
        if (value is NativeList l) { Ccw.ComAddRef(l.Pointer); return l.Pointer; }
        /* a stand-in of an application object that is not an element (a converter, a layout): the application's object itself */
        if (NativeControls.SeparateNative(value) is var native && native != IntPtr.Zero)
        {
            Ccw.ComAddRef(native);
            return native;
        }
        /* a list of framework objects without a runtime class of its own (VisualState.StateTriggers, VisualStateGroup.States,
         * MenuFlyoutSubItem.Items, whose class is Uno's): IVector of their class over it, before a shim of its base class
         * (DependencyObject) without a list interface. Not the stand-in of a list class of the application (a set of animations in a
         * list of sets): that is the application's object, which it casts to its own class */
        if (value is System.Collections.IEnumerable and not string and not Mux.UIElement && NativeControls.NativeOf(value) == IntPtr.Zero && FrameworkList(value) is { } frameworkList &&
            (value.GetType().IsGenericType || !Shim.HasOwnClass(value.GetType()))) return Ccw.Get(frameworkList);
        /* framework objects (elements, event arguments, ...) through their shims */
        if (value != null && value is not string && !value.GetType().IsPrimitive && Shim.TryFor(value) is { } shim)
            return Ccw.Get(shim);
        /* a list class of Uno's own without a runtime class (Frame.BackStack's PageStackEntryTrackerCollection) */
        if (value is System.Collections.IEnumerable and not string && FrameworkList(value) is { } ownList) return Ccw.Get(ownList);
        switch (value)
        {
        case null: return IntPtr.Zero;
        case string s:
        {
            var h = HString.Create(s);
            Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateString(Statics(), h, &result));
            HString.Delete(h);
            return AsReference(result, "string");
        }
        case bool b: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateBoolean(Statics(), (byte)(b ? 1 : 0), &result)); return AsReference(result, "b1");
        case double v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateDouble(Statics(), v, &result)); return AsReference(result, "f8");
        case int i: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateInt32(Statics(), i, &result)); return AsReference(result, "i4");
        case char v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateChar16(Statics(), v, &result)); return AsReference(result, "c2");
        case byte v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateUInt8(Statics(), v, &result)); return AsReference(result, "u1");
        case short v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateInt16(Statics(), v, &result)); return AsReference(result, "i2");
        case ushort v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateUInt16(Statics(), v, &result)); return AsReference(result, "u2");
        case uint v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateUInt32(Statics(), v, &result)); return AsReference(result, "u4");
        case long v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateInt64(Statics(), v, &result)); return AsReference(result, "i8");
        case ulong v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateUInt64(Statics(), v, &result)); return AsReference(result, "u8");
        case float v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateSingle(Statics(), v, &result)); return AsReference(result, "f4");
        case Guid v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateGuid(Statics(), v, &result)); return AsReference(result, "g16");
        case TimeSpan v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateTimeSpan(Statics(), v.Ticks, &result)); return AsReference(result, "struct(Windows.Foundation.TimeSpan;i8)");
        case DateTimeOffset v: Marshal.ThrowExceptionForHR(Foundation_IPropertyValueStatics_Call.CreateDateTime(Statics(), ToDateTime(v), &result)); return AsReference(result, "struct(Windows.Foundation.DateTime;i8)");
        case Uri u: return MakeUri(u);
        /* the arguments of a list's change as those of an event of a control (TabView.TabItemsChanged) */
        case Windows.Foundation.Collections.IVectorChangedEventArgs v:
            return Ccw.Get(new VectorChangedArgs((int)v.CollectionChange, v.Index), VectorChangedArgs.Iid);
        /* a list of objects (RadioButtons.Items, an ObservableCollection<object>): IVector<Object> over it, one per list */
        case IList<object> list:
            return Ccw.Get(objectLists.GetValue(list, l => new VectorShim(new AbiList<object>((IList<object>)l), false, "Windows.Foundation.Collections.IVector`1<Object>")));
        default: return StructReference.Box(value) is var r && r != IntPtr.Zero ? r : throw new NotSupportedException("cannot box " + value.GetType().FullName);
        }
    }

    /* a System.Uri as the system's Windows.Foundation.Uri (ResourceDictionary.Source, FrameworkElement.BaseUri); the text as it
     * was given, which that class takes with escapes and all. A relative one has no such object: null, as for no URI. */
    static IntPtr MakeUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri) { Ccw.Log($"a relative URI as an object: {uri.OriginalString}"); return IntPtr.Zero; }
        IntPtr name = HString.Create("Windows.Foundation.Uri"), text = HString.Create(uri.OriginalString), factory = IntPtr.Zero, result = IntPtr.Zero;
        try
        {
            var iid = new Guid("44a9796f-723e-4fdf-a218-033e75b0c084");     /* IUriRuntimeClassFactory; CreateUri is its first method */
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, &iid, &factory));
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)factory)[6])(factory, text, &result));
            return result;
        }
        finally
        {
            if (factory != IntPtr.Zero) Ccw.ComRelease(factory);
            HString.Delete(text);
            HString.Delete(name);
        }
    }

    static readonly ConditionalWeakTable<object, VectorShim> frameworkLists = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, (Type List, string Class, Guid Iid)?> frameworkListTypes = new();

    internal static VectorShim? ListOf(object value) => FrameworkList(value);
    const string itemCollection = "Windows.UI.Xaml.Controls.ItemCollection";

    /* the vector over a value that is an IList<T> of a Uno framework class with a generated default interface, else null */
    static VectorShim? FrameworkList(object value)
    {
        /* the items of a list, a tab view, a menu: a list of objects, whose changes can be heard. Without its interfaces an application that calls the
         * first of them without asking, as C++/WinRT does, called past the end of the table: Terminal ended there, or not, by what lay behind it. */
        if (value is Mux.Controls.ItemCollection items)
            return frameworkLists.GetValue(items, v => new VectorShim(new AbiList<object>((Mux.Controls.ItemCollection)v), false, itemCollection) { UnoObject = v });
        var known = frameworkListTypes.GetOrAdd(value.GetType(), t =>
        {
            const string uno = "Microsoft.UI.Xaml.";
            foreach (var i in t.GetInterfaces())
            {
                if (!i.IsGenericType || i.GetGenericTypeDefinition() != typeof(IList<>)) continue;
                var element = i.GetGenericArguments()[0];
                /* CommandBarFlyout.PrimaryCommands: IObservableVector<ICommandBarElement>, of an interface */
                if (element == typeof(Mux.Controls.ICommandBarElement))
                    return (typeof(AbiList<Mux.Controls.ICommandBarElement>), "", Iids.UI_Xaml_Controls_ICommandBarElement);
                if (element.FullName is not { } name || !name.StartsWith(uno, StringComparison.Ordinal)) continue;
                /* Microsoft.UI.Xaml.Media.Animation.Timeline: Iids.UI_Xaml_Media_Animation_ITimeline */
                int dot = name.LastIndexOf('.');
                var field = typeof(Iids).GetField("UI_Xaml_" + (name[uno.Length..(dot + 1)] + "I" + name[(dot + 1)..]).Replace('.', '_'));
                if (field?.GetValue(null) is Guid iid) return (typeof(AbiList<>).MakeGenericType(element), "Windows.UI.Xaml." + name[uno.Length..], iid);
            }
            return null;
        });
        if (known is not { } k) return null;
        return frameworkLists.GetValue(value, v => new VectorShim((IAbiList)Activator.CreateInstance(k.List, v)!, (k.Class, k.Iid),
                                                                  k.Class.Length == 0 ? "Windows.Foundation.Collections.IObservableVector`1<Windows.UI.Xaml.Controls.ICommandBarElement>"
                                                                  : $"Windows.Foundation.Collections.IVector`1<{k.Class}>")
            { UnoObject = v });   /* the way back: an application may pass the list on as an object */
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Guid> referenceIids = new();

    /* a PropertyValue as its IReference<T>, the interface a WinRT caller of an IReference<T> result calls get_Value on
     * (slot 6) without a QueryInterface; still a valid IInspectable for Object results. IPropertyValue's slot 6 is
     * get_Type, a 4-byte enum: handed out as IReference<bool>, it overwrote the caller's 1-byte bool (x86 cookie
     * failure, CheckBox.IsChecked always true) */
    static IntPtr AsReference(IntPtr value, string signature)
    {
        var iid = referenceIids.GetOrAdd(signature, s => PInterface.Iid("pinterface({61c17706-2d65-11e0-9ae8-d48564015472};" + s + ")"));
        if (Ccw.QueryInterface(value, iid, out var reference) < 0) return value;
        Ccw.ComRelease(value);
        return reference;
    }

    /* the runtime class of a native object when it is a Windows.UI.Composition class, else null */
    static readonly Guid IID_IInspectable = new("af86e2e0-b12d-4c6a-9c5a-d7aa65101e90");

    static string? ForeignComposition(IntPtr p)
    {
        /* through IInspectable: a pointer given as IUnknown has no GetRuntimeClassName at slot 4 */
        if (Ccw.QueryInterface(p, IID_IInspectable, out var inspectable) < 0) return null;
        try
        {
            IntPtr h;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)inspectable)[4])(inspectable, &h) < 0) return null;
            var name = HString.Read(h);
            HString.Delete(h);
            return name.StartsWith("Windows.UI.Composition.", StringComparison.Ordinal) ? name : null;
        }
        finally { Ccw.ComRelease(inspectable); }
    }

    /* the managed value behind an IInspectable: the Uno object of a shim, or the value of an IPropertyValue */
    public static object? Unbox(IntPtr p)
    {
        if (p == IntPtr.Zero) return null;
        if (Shim.UnoOf(p) is { } uno) return uno;
        /* a structure the application got from the shim as an object (a Thickness of a resource dictionary) */
        if (Ccw.Unwrap(p) is StructReference boxed) return boxed.Value;
        /* a composition object that is not one of the shim's (Wine's Windows.UI.Composition, another compositor): the
         * shim's composition is Uno's, it cannot take part; E_INVALIDARG to the caller, never a silent null */
        if (ForeignComposition(p) is { } foreign)
            throw new ArgumentException($"foreign composition object {foreign} (the shim's composition objects come only from ElementCompositionPreview)");
        if (Ccw.QueryInterface(p, Iids.Foundation_IPropertyValue, out var pv) < 0)
        {
            /* the application's own objects: a command as .NET's ICommand, anything else kept as it is */
            if (Ccw.QueryInterface(p, Iids.UI_Xaml_Input_ICommand, out var command) >= 0) return new NativeCommand(command);
            if (NativeList.From(p) is { } list) return list;
            return NativeObject.For(p);
        }
        try
        {
            int type;
            Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.get_Type(pv, &type));
            switch (type)
            {
            /* PropertyType: UInt8 1, Int16 2, UInt16 3, Int32 4, UInt32 5, Int64 6, UInt64 7, Single 8, Double 9,
             * Char16 10, Boolean 11, String 12, DateTime 14, TimeSpan 15, Guid 16, Point 17, Size 18, Rect 19 */
            case 1: { byte v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetUInt8(pv, &v)); return v; }
            case 2: { short v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetInt16(pv, &v)); return v; }
            case 3: { ushort v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetUInt16(pv, &v)); return v; }
            case 4: { int v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetInt32(pv, &v)); return v; }
            case 5: { uint v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetUInt32(pv, &v)); return v; }
            case 6: { long v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetInt64(pv, &v)); return v; }
            case 7: { ulong v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetUInt64(pv, &v)); return v; }
            case 8: { float v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetSingle(pv, &v)); return v; }
            case 9: { double v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetDouble(pv, &v)); return v; }
            case 10: { char v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetChar16(pv, &v)); return v; }
            case 14: { long v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetDateTime(pv, &v)); return FromDateTime(v); }
            case 15: { long v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetTimeSpan(pv, &v)); return TimeSpan.FromTicks(v); }
            case 17: { Foundation_Point v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetPoint(pv, &v)); return new Windows.Foundation.Point(v.X, v.Y); }
            case 18: { Foundation_Size v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetSize(pv, &v)); return new Windows.Foundation.Size(v.Width, v.Height); }
            case 19: { Foundation_Rect v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetRect(pv, &v)); return new Windows.Foundation.Rect(v.X, v.Y, v.Width, v.Height); }
            case 16: { Guid v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetGuid(pv, &v)); return v; }
            case 11: { byte v; Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetBoolean(pv, &v)); return v != 0; }
            case 12:
            {
                IntPtr h;
                Marshal.ThrowExceptionForHR(Foundation_IPropertyValue_Call.GetString(pv, &h));
                var s = HString.Read(h);
                HString.Delete(h);
                return s;
            }
            case 20 when Ccw.QueryInterface(p, ReferenceTypeName, out var reference) >= 0:
            {
                /* a boxed TypeName (Control.DefaultStyleKey): the .NET type standing for it */
                TypeName name;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, TypeName*, int>)(*(IntPtr**)reference)[6])(reference, &name);
                Ccw.ComRelease(reference);
                Marshal.ThrowExceptionForHR(hr);
                var text = HString.Read(name.Name);
                var comma = text.IndexOf(',');
                var full = comma > 0 ? text[..comma].Trim() : text;
                Type? result = name.Kind == 2 ? NativeControls.StandIn(full) : null;
                result ??= NativeTypes.For(name);
                HString.Delete(name.Name);
                return result;
            }
            /* any other IReference<T> (a boxed enum or structure of the application, MyVirtualKey): kept as it is, as the
             * application's object, and given back to it as it was */
            /* (and arrays, 1025 and on) */
            case 20 or > 1024: return NativeObject.For(p);
            default: throw new NotSupportedException($"property value of type {type}");
            }
        }
        finally
        {
            Ccw.ComRelease(pv);
        }
    }

    /* Windows.Foundation.DateTime: 100 ns since 1601, UTC, and negative before (an application's default(DateTimeOffset)),
     * which .NET's file times do not allow. As a local time, except where that would leave .NET's range. */
    static readonly long year1601 = new DateTime(1601, 1, 1).Ticks;
    internal static long ToDateTime(DateTimeOffset date) => date.UtcTicks - year1601;
    internal static DateTimeOffset FromDateTime(long value)
    {
        var utc = new DateTimeOffset(value + year1601, TimeSpan.Zero);
        var local = utc.ToLocalTime();
        return local.UtcTicks == utc.UtcTicks ? local : utc;
    }

    /* IReference<Windows.UI.Xaml.Interop.TypeName> */
    static readonly Guid ReferenceTypeName = PInterface.Iid("pinterface({61c17706-2d65-11e0-9ae8-d48564015472};" +
        "struct(Windows.UI.Xaml.Interop.TypeName;string;enum(Windows.UI.Xaml.Interop.TypeKind;i4)))");

    public static double? UnboxDouble(IntPtr p) => p == IntPtr.Zero ? null : Convert.ToDouble(Unbox(p), System.Globalization.CultureInfo.InvariantCulture);
}

/* the list operations the vector needs, over any IList<T> of Uno */
public interface IAbiList
{
    int Count { get; }
    object? this[int index] { get; set; }
    int IndexOf(object? item);
    void Insert(int index, object? item);
    void RemoveAt(int index);
    void Add(object? item);
    void Clear();
}

public sealed class AbiList<T>(IList<T> inner) : IAbiList
{
    public int Count => inner.Count;
    public object? this[int index] { get => inner[index]; set => inner[index] = (T)value!; }
    public int IndexOf(object? item) => item is T t ? inner.IndexOf(t) : -1;
    public void Insert(int index, object? item) => inner.Insert(index, (T)item!);
    public void RemoveAt(int index) => inner.RemoveAt(index);
    public void Add(object? item) => inner.Add((T)item!);
    public void Clear() => inner.Clear();
}

/* a runtime class with members of its own that is a vector too: its list interfaces are those of the vector it holds */
public unsafe interface IVectorOwner
{
    VectorShim Vector { get; }
    int AddVectorChanged(IntPtr handler, long* token);
    int RemoveVectorChanged(long token);
}

/* IVector<T>, IIterable<T>, IObservableVector<T> over a Uno list; T is a runtime class (its items are shims, passed
 * as its default interface: UIElement, SetterBase) or Object (boxed values too) */
public unsafe class VectorShim : ShimObject
{
    const string IVector = "{913337e9-11a1-4345-a3a2-4e7f956e222d}", IIterable = "{faa585ea-6214-4217-afda-7f46de5869b3}",
                 IObservableVector = "{5917eb53-50b4-4a0d-b309-65862b3f1dbc}", IVectorView = "{bbe1fa4c-b0e3-4583-baef-1f1b2e483e56}";

    readonly IAbiList list;
    readonly Guid? elementIid;    /* the default interface of T when T is a runtime class; null for Object */
    readonly string? elementClass;
    readonly string className;
    readonly (Guid, IntPtr, Func<object, bool>)[] table;

    public const string ObjectSig = "cinterface(IInspectable)";

    public VectorShim(IAbiList list, bool elements, string className)
        : this(list, elements ? ("Windows.UI.Xaml.UIElement", Iids.UI_Xaml_IUIElement) : null, className) { }

    /* element: T's runtime class name and default interface, null for Object; extra: the collection class's own
     * interfaces (SetterBaseCollection's IsSealed) */
    public VectorShim(IAbiList list, (string Class, Guid Iid)? element, string className,
                      params (Guid, IntPtr, Func<object, bool>)[] extra)
    {
        this.list = list;
        elementIid = element?.Iid;
        elementClass = element?.Class;
        this.className = className;
        var t = ElementSigOf(element);
        table = [(PInterface.Iid($"pinterface({IVector};{t})"), VectorVtbl, _ => true),
                 (PInterface.Iid($"pinterface({IIterable};{t})"), IterableVtbl, _ => true),
                 (PInterface.Iid($"pinterface({IObservableVector};{t})"), ObservableVtbl, _ => true), .. extra];
    }

    /* IVectorView<T> and IIterable<T> over the same list, read as it is: IVector.GetView, and methods that return a view */
    VectorShim(IAbiList list, (string Class, Guid Iid)? element)
    {
        this.list = list;
        elementIid = element?.Iid;
        elementClass = element?.Class;
        className = $"Windows.Foundation.Collections.IVectorView`1<{element?.Class ?? "Object"}>";
        var t = ElementSigOf(element);
        table = [(PInterface.Iid($"pinterface({IVectorView};{t})"), ViewVtbl, _ => true), (PInterface.Iid($"pinterface({IIterable};{t})"), IterableVtbl, _ => true)];
    }

    /* the pointer an application gets for an IVectorView of T */
    internal static IntPtr View(IAbiList list, (string Class, Guid Iid)? element)
    {
        var view = new VectorShim(list, element);
        return Ccw.Get(view, view.table[0].Item1);
    }

    public override string RuntimeClassName => className;
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    /* IVector<T> (or IVectorView<T>); IObservableVector<T> for a property of that type and for the two classes that have it
     * as their default */
    internal override Guid? DefaultInterface =>
        className is "Windows.UI.Xaml.Controls.ItemCollection" or "Windows.UI.Xaml.DependencyObjectCollection"
                  or "Windows.UI.Xaml.Controls.CommandBarElementCollection" ||
        className.StartsWith("Windows.Foundation.Collections.IObservableVector`1", StringComparison.Ordinal) ? table[2].Item1 : table[0].Item1;

    /* IVector<T> and IIterable<T>: what a list class has that does not report its changes */
    internal (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[] ListInterfaces => className == "Windows.UI.Xaml.Controls.ItemCollection" ? table : table[..2];

    /* the Uno collection, for the collection class's own interfaces */
    public object? Source { get; init; }

    IntPtr ToNative(object? item)
    {
        if (elementIid is not { } iid) return Boxing.BoxObject(item);
        /* Uno's GroupStyle is no DependencyObject */
        return item is Mux.DependencyObject or Mux.Controls.GroupStyle or Microsoft.UI.Composition.CompositionObject ? Ccw.Get(Shim.For(item), iid) : IntPtr.Zero;
    }

    object? FromNative(IntPtr p) => elementIid != null ? Shim.UnoOf(p) : Boxing.UnboxObject(p);

    static VectorShim Self(IntPtr block)
    {
        var target = (ShimObject)Ccw.Target(block);
        return target.ListVector ?? (target is IVectorOwner owner ? owner.Vector : (VectorShim)target);
    }

    static int Run(string what, Func<int> body)
    {
        if (Ccw.Calls) Ccw.Log("call " + what);
        try { return body(); }
        catch (ArgumentOutOfRangeException) { return unchecked((int)0x8000000B); }   /* E_BOUNDS */
        catch (Exception e) { return Ccw.Fail(what, e); }
    }

    // ---- IVector<T>: GetAt, get_Size, GetView, IndexOf, SetAt, InsertAt, RemoveAt, Append, RemoveAtEnd, Clear,
    //      GetMany, ReplaceAll ----

    static readonly IntPtr VectorVtbl = MakeVector();

    static IntPtr MakeVector()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(VectorShim), sizeof(IntPtr) * 18);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)&GetAt;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetSize;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetView;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, byte*, int>)&IndexOf;
        v[10] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)&SetAt;
        v[11] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)&InsertAt;
        v[12] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, int>)&RemoveAt;
        v[13] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&Append;
        v[14] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&RemoveAtEnd;
        v[15] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Clear;
        v[16] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, uint*, int>)&GetMany;
        v[17] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)&ReplaceAll;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetAt(IntPtr b, uint index, IntPtr* item) => Run("IVector.GetAt", () => { var s = Self(b); *item = s.ToNative(s.list[(int)index]); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetSize(IntPtr b, uint* size) => Run("IVector.get_Size", () => { *size = (uint)Self(b).list.Count; return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetView(IntPtr b, IntPtr* view) => Run("IVector.GetView", () =>
    {
        var s = Self(b);
        *view = View(s.list, s.elementIid is { } iid && s.elementClass != null ? (s.elementClass, iid) : null);
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int IndexOf(IntPtr b, IntPtr item, uint* index, byte* found) => Run("IVector.IndexOf", () =>
    {
        var s = Self(b);
        int i = s.list.IndexOf(s.FromNative(item));
        *found = (byte)(i >= 0 ? 1 : 0);
        *index = (uint)Math.Max(i, 0);
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetAt(IntPtr b, uint index, IntPtr item) => Run("IVector.SetAt", () => { var s = Self(b); s.list[(int)index] = s.FromNative(item); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int InsertAt(IntPtr b, uint index, IntPtr item) => Run("IVector.InsertAt", () => { var s = Self(b); s.list.Insert((int)index, s.FromNative(item)); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int RemoveAt(IntPtr b, uint index) => Run("IVector.RemoveAt", () => { Self(b).list.RemoveAt((int)index); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Append(IntPtr b, IntPtr item) => Run("IVector.Append", () => { var s = Self(b); s.list.Add(s.FromNative(item)); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int RemoveAtEnd(IntPtr b) => Run("IVector.RemoveAtEnd", () => { var s = Self(b); s.list.RemoveAt(s.list.Count - 1); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Clear(IntPtr b) => Run("IVector.Clear", () => { Self(b).list.Clear(); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMany(IntPtr b, uint start, uint capacity, IntPtr* items, uint* actual) => Run("IVector.GetMany", () =>
    {
        var s = Self(b);
        uint n = 0;
        for (int i = (int)start; i < s.list.Count && n < capacity; i++) items[n++] = s.ToNative(s.list[i]);
        *actual = n;
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ReplaceAll(IntPtr b, uint count, IntPtr* items) => Run("IVector.ReplaceAll", () =>
    {
        var s = Self(b);
        s.list.Clear();
        for (uint i = 0; i < count; i++) s.list.Add(s.FromNative(items[i]));
        return 0;
    });

    // ---- IVectorView<T>: GetAt, get_Size, IndexOf, GetMany ----

    static readonly IntPtr ViewVtbl = MakeView();

    static IntPtr MakeView()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(VectorShim), sizeof(IntPtr) * 10);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)&GetAt;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetSize;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, byte*, int>)&IndexOf;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, uint*, int>)&GetMany;
        return (IntPtr)v;
    }

    // ---- IIterable<T>.First, IObservableVector<T> (VectorChanged: accepted, not raised yet) ----

    static readonly IntPtr IterableVtbl = MakeIterable();
    static readonly IntPtr ObservableVtbl = MakeObservable();

    static IntPtr MakeIterable()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(VectorShim), sizeof(IntPtr) * 7);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&First;
        return (IntPtr)v;
    }

    static IntPtr MakeObservable()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(VectorShim), sizeof(IntPtr) * 8);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)&AddVectorChanged;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, long, int>)&RemoveVectorChanged;
        return (IntPtr)v;
    }

    /* the element of the list as the application gets it, and the count: what an iterator over it reads */
    internal int Count => list.Count;
    internal IntPtr NativeAt(int index) => ToNative(list[index]);
    internal string ElementSig => ElementSigOf(elementIid is { } iid && elementClass != null ? (elementClass, iid) : null);

    /* T's signature: a runtime class (rc), an interface (an empty class name: CommandBar's ICommandBarElement) or Object */
    static string ElementSigOf((string Class, Guid Iid)? element) =>
        element is not { } e ? ObjectSig : e.Class.Length == 0 ? PInterface.Sig(e.Iid) : $"rc({e.Class};{PInterface.Sig(e.Iid)})";

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int First(IntPtr b, IntPtr* iterator) => Run("IIterable.First", () =>
    {
        var s = Self(b);
        *iterator = Ccw.Get(new IteratorShim(s));
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int AddVectorChanged(IntPtr b, IntPtr handler, long* token) => Run("IObservableVector.add_VectorChanged", () =>
    {
        if (Ccw.Target(b) is IVectorOwner owner) return owner.AddVectorChanged(handler, token);
        Ccw.NotImplemented("IObservableVector.add_VectorChanged (accepted, not raised)");
        *token = Shim.Token();
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int RemoveVectorChanged(IntPtr b, long token) =>
        Run("IObservableVector.remove_VectorChanged", () => Ccw.Target(b) is IVectorOwner owner ? owner.RemoveVectorChanged(token) : 0);
}

/* IIterator<T> over a VectorShim (T is Object, or the runtime class the vector holds): the list is read as it is, by index */
public sealed unsafe class IteratorShim : ShimObject
{
    readonly VectorShim owner;
    readonly (Guid, IntPtr, Func<object, bool>)[] table;
    int index;

    public IteratorShim(VectorShim owner)
    {
        this.owner = owner;
        table = [(PInterface.Iid($"pinterface({{6a79e863-4300-459a-9966-cbb660963ee1}};{owner.ElementSig})"), IteratorVtbl, _ => true)];
    }

    public override string RuntimeClassName => "Windows.Foundation.Collections.IIterator`1";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static IteratorShim Self(IntPtr block) => (IteratorShim)Ccw.Target(block);

    static readonly IntPtr IteratorVtbl = MakeIterator();

    static IntPtr MakeIterator()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(IteratorShim), sizeof(IntPtr) * 10);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetCurrent;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&GetHasCurrent;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&MoveNext;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, uint*, int>)&GetMany;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCurrent(IntPtr b, IntPtr* item)
    {
        var s = Self(b);
        *item = IntPtr.Zero;
        if (s.index >= s.owner.Count) return unchecked((int)0x8000000B);   /* E_BOUNDS */
        try { *item = s.owner.NativeAt(s.index); return 0; }
        catch (Exception e) { return Ccw.Fail("IIterator.get_Current", e); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetHasCurrent(IntPtr b, byte* has) { var s = Self(b); *has = (byte)(s.index < s.owner.Count ? 1 : 0); return 0; }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int MoveNext(IntPtr b, byte* has)
    {
        var s = Self(b);
        if (s.index < s.owner.Count) s.index++;
        *has = (byte)(s.index < s.owner.Count ? 1 : 0);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMany(IntPtr b, uint capacity, IntPtr* items, uint* actual)
    {
        var s = Self(b);
        uint n = 0;
        try
        {
            while (s.index < s.owner.Count && n < capacity) items[n++] = s.owner.NativeAt(s.index++);
            *actual = n;
            return 0;
        }
        catch (Exception e) { return Ccw.Fail("IIterator.GetMany", e); }
    }
}

/* Style.Setters: a SetterBaseCollection, IVector<SetterBase> over Uno's, with its IsSealed */
public unsafe partial class UI_Xaml_Style
{
    static readonly Guid ISetterBaseCollection = new("03c40ca8-909e-4117-811c-a4529496bdf1");
    static readonly IntPtr SetterBaseCollectionVtbl = MakeSetterBaseCollection();
    VectorShim? setters;

    static IntPtr MakeSetterBaseCollection()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Xaml_Style), sizeof(IntPtr) * 7);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&GetIsSealed;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetIsSealed(IntPtr b, byte* result)
    {
        *result = ((VectorShim)Ccw.Target(b)).Source is Mux.SetterBaseCollection c && c.IsSealed ? (byte)1 : (byte)0;
        return 0;
    }

    int IUI_Xaml_IStyle_Abi.get_Setters(IntPtr* result)
    {
        var c = ((Mux.Style)UnoObject!).Setters;
        setters ??= new VectorShim(new AbiList<Mux.SetterBase>(c), ("Windows.UI.Xaml.SetterBase", Iids.UI_Xaml_ISetterBase),
                                   "Windows.UI.Xaml.SetterBaseCollection", (ISetterBaseCollection, SetterBaseCollectionVtbl, _ => true))
                   { Source = c };
        *result = Ccw.GetDefault(setters);
        return 0;
    }
}
