// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Dependency properties registered by native code (C++/CX and C++/WinRT applications, WinUI 2) over Uno's property
// system: PropertyMetadata, DependencyProperty.Register/RegisterAttached, DependencyObject.GetValue/SetValue/...,
// property-changed callbacks into native code.
//
// Native owner and property types are TypeNames, not .NET types. Each native type gets a .NET stand-in type of its own
// (emitted, empty) so that Uno's registry, keyed by owner type and name, keeps the properties of different native
// classes apart; primitive and Windows.UI.Xaml types map to their .NET and Uno counterparts. Values cross as IInspectable:
// property values (IPropertyValue) become .NET values, shims their Uno objects, any other native object a NativeObject
// that keeps it alive, and back.
using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

/* .NET types for TypeNames */
static class NativeTypes
{
    static readonly ModuleBuilder module = AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("XamlShim.NativeTypes"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("XamlShim.NativeTypes");
    static readonly ConcurrentDictionary<string, Type> standIns = new();
    static readonly ConcurrentDictionary<Type, string> names = new();

    /* Windows' types that .NET has under names of its own (either kind of name: host probe dp1). A property of such a type took no value from a
     * binding while it was one of the application's unknown types (the length of Media Player's progress slider). */
    static readonly Dictionary<string, Type> projected = new()
    {
        ["Windows.Foundation.TimeSpan"] = typeof(TimeSpan), ["Windows.Foundation.DateTime"] = typeof(DateTimeOffset),
    };
    public static string? ProjectedName(Type t) => projected.FirstOrDefault(p => p.Value == t).Key;

    /* what a property of a value type holds when nothing or null was given: zero, for a date Windows' zero, 1601 */
    public static object? Zero(Type t) => t == typeof(DateTimeOffset) ? DateTimeOffset.FromFileTime(0).ToUniversalTime()
                                        : t.IsValueType && t != typeof(void) ? Activator.CreateInstance(t) : null;

    static readonly Dictionary<string, Type> primitives = new()
    {
        ["Boolean"] = typeof(bool), ["Char16"] = typeof(char), ["UInt8"] = typeof(byte), ["Int16"] = typeof(short),
        ["UInt16"] = typeof(ushort), ["Int32"] = typeof(int), ["UInt32"] = typeof(uint), ["Int64"] = typeof(long),
        ["UInt64"] = typeof(ulong), ["Single"] = typeof(float), ["Double"] = typeof(double), ["String"] = typeof(string),
        ["Object"] = typeof(object), ["Guid"] = typeof(Guid),
    };

    static NativeTypes()
    {
        /* native owner types are stand-ins: the property's owner is never the Uno object's own type */
        global::Uno.UI.FeatureConfiguration.DependencyProperty.ValidatePropertyOwnerOnReadWrite = false;
    }

    public static Type For(TypeName type)
    {
        var name = HString.Read(type.Name);
        if (projected.TryGetValue(name, out var system)) return system;
        if (type.Kind == 0) return primitives.TryGetValue(name, out var p) ? p : typeof(object);
        if (type.Kind == 1 && Known(name) is { } known) return known;
        if (NullableOf(name) is { } nullable)
        {
            names.TryAdd(nullable, name);
            return nullable;
        }
        /* an application control: its stand-in for Uno's XAML reader, so that the properties it registers are found
         * on the type the reader creates (style setters, attributes) */
        var comma = name.IndexOf(',');
        if (type.Kind == 2 && NativeControls.StandIn(comma > 0 ? name[..comma].Trim() : name) is { } control)
        {
            names.TryAdd(control, name);
            return control;
        }
        return StandIn(name);
    }

    /* a value that may be missing (double? of an application in .NET: System.Nullable`1[[System.Double, ...]]; IReference<Double> of C++): text and
     * resources are converted for the property then */
    internal static Type? NullableOf(string name)
    {
        string inner;
        if (name.StartsWith("System.Nullable`1[[", StringComparison.Ordinal)) inner = name["System.Nullable`1[[".Length..].Split(',', ']')[0].Trim();
        else if (name.StartsWith("Windows.Foundation.IReference`1<", StringComparison.Ordinal) && name.EndsWith('>')) inner = name["Windows.Foundation.IReference`1<".Length..^1];
        else return null;
        return inner switch
        {
            "System.Double" or "Double" => typeof(double?),
            "System.Single" or "Single" => typeof(float?),
            "System.Int32" or "Int32" => typeof(int?),
            "System.Boolean" or "Boolean" => typeof(bool?),
            "System.TimeSpan" or "Windows.Foundation.TimeSpan" => typeof(TimeSpan?),
            _ => null,
        };
    }

    public static Type? UnoType(string winrtName) => Known(winrtName);

    static readonly ConcurrentDictionary<string, Type?> systemEnums = new();

    /* an enumeration of the system outside XAML (Windows.System.VirtualKey), to convert a text to it. For() keeps such a type opaque:
     * the values an application stores in its own properties of that type are given back as they came. */
    public static Type? SystemEnum(string name) => !name.StartsWith("Windows.", StringComparison.Ordinal) ? null : systemEnums.GetOrAdd(name, n =>
        AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic).Select(a => a.GetType(n)).FirstOrDefault(t => t is { IsEnum: true }));

    /* Windows.UI.Xaml.X is Uno's Microsoft.UI.Xaml.X; the Windows.Foundation and Windows.UI structs are Uno's own */
    static Type? Known(string name)
    {
        string? uno = name.StartsWith("Windows.UI.Xaml.", StringComparison.Ordinal) ? "Microsoft.UI.Xaml." + name["Windows.UI.Xaml.".Length..]
                    : name.StartsWith("Windows.UI.Composition.", StringComparison.Ordinal) ? "Microsoft.UI.Composition." + name["Windows.UI.Composition.".Length..]
                    : name.StartsWith("Windows.Foundation.", StringComparison.Ordinal) || name.StartsWith("Windows.UI.", StringComparison.Ordinal) ? name
                    : null;
        if (uno == null) return null;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (!assembly.IsDynamic && assembly.GetType(uno) is { } t) return t;
        return null;
    }

    public static Type StandIn(string name) => standIns.GetOrAdd(name, n =>
    {
        var clean = new string(n.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '_' ? c : '_').ToArray());
        lock (module)
        {
            var builder = module.DefineType("Native." + clean, TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class);
            builder.SetCustomAttribute(new(typeof(System.ComponentModel.TypeConverterAttribute).GetConstructor([typeof(Type)])!, [typeof(NativeValueConverter)]));
            var t = builder.CreateType();
            names[t] = n;
            return t;
        }
    });

    /* the native name of a stand-in, or null */
    public static string? NativeName(Type t) => names.TryGetValue(t, out var n) ? n : null;
}

/* A binding or an attribute whose target property has a type of the application (Media Player's DurationTextBlock.ViewModel, an interface; an IElementFactory,
 * which a DataTemplate is; a base class of the application's, which its stand-ins do not derive from) asks for a converter to that type, since no .NET object
 * is one: the object is the value, as it is, and the application gets its own. A text is read by the type's metadata, or becomes an address; one that
 * neither can read leaves the property as it is (a whole control would fail with it). All kinds of stand-in name this converter. */
sealed class NativeValueConverter(Type type) : System.ComponentModel.TypeConverter
{
    /* TypeDescriptor gives the type; Uno's reader makes a converter without */
    public NativeValueConverter() : this(typeof(object)) { }

    static bool Is(Type type) => !type.IsValueType && type != typeof(string);
    public override bool CanConvertFrom(System.ComponentModel.ITypeDescriptorContext? context, Type sourceType) => Is(sourceType);
    public override object? ConvertFrom(System.ComponentModel.ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object value) =>
        value != null && Is(value.GetType()) ? value
        : value is string text ? FromText(NativeTypes.NativeName(type) ?? type.FullName ?? "", text) ?? Mux.DependencyProperty.UnsetValue
        : base.ConvertFrom(context, culture, value!);

    static object? FromText(string name, string text)
    {
        var comma = name.IndexOf(',');
        if (comma > 0) name = name[..comma].Trim();
        if (name is "System.Uri" or "Windows.Foundation.Uri") return Uri.TryCreate(text, UriKind.Absolute, out var address) ? address : null;
        var value = NativeControls.FromText(name, text);
        if (value == null) Ccw.Log($"\"{text}\" is no {name}");
        return value;
    }
}

/* a native object that is not a shim: kept alive while Uno holds the value */
/* Uno binds ({Binding Path}) through .NET reflection and through System.Dynamic for the objects that have none: the
 * members of the application's object are its ICustomPropertyProvider's (the C++/CX compiler makes every [Bindable]
 * class one), as XAML on Windows reads them, and its INotifyPropertyChanged is Uno's. */
sealed unsafe class NativeObject : System.Dynamic.DynamicObject, System.ComponentModel.INotifyPropertyChanged
{
    public readonly IntPtr Pointer;
    /* the object's identity (its IUnknown): the same object read twice (a list's item) is equal */
    readonly IntPtr identity;
    IntPtr provider;                                         /* ICustomPropertyProvider, AddRef'd, or zero */
    bool providerKnown;
    readonly Dictionary<string, IntPtr> properties = new();  /* ICustomProperty by name, AddRef'd, or zero */
    System.ComponentModel.PropertyChangedEventHandler? changed;
    bool subscribed;

    public NativeObject(IntPtr p)
    {
        Pointer = p;
        Ccw.ComAddRef(p);
        if (Ccw.QueryInterface(p, Ccw.IID_IUnknown, out var unknown) >= 0) { identity = unknown; Ccw.ComRelease(unknown); }
        else identity = p;
    }
    ~NativeObject()
    {
        Ccw.ComRelease(Pointer);   /* COM objects of these applications are free-threaded or agile */
        if (provider != IntPtr.Zero) Ccw.ComRelease(provider);
        foreach (var p in properties.Values) if (p != IntPtr.Zero) Ccw.ComRelease(p);
    }
    /* one wrapper per native object while it lives: Uno compares objects by reference (NavigationView's SelectedItem), so the same
     * object read twice (a list's item, the selection) must be the same .NET object */
    static readonly Dictionary<IntPtr, WeakReference<NativeObject>> wrappers = new();
    public static NativeObject For(IntPtr p)
    {
        IntPtr id = p;
        if (Ccw.QueryInterface(p, Ccw.IID_IUnknown, out var unknown) >= 0) { id = unknown; Ccw.ComRelease(unknown); }
        lock (wrappers)
        {
            if (wrappers.TryGetValue(id, out var weak) && weak.TryGetTarget(out var known)) return known;
            var created = new NativeObject(p);
            wrappers[id] = new WeakReference<NativeObject>(created);
            if (wrappers.Count > 4096) foreach (var dead in wrappers.Where(w => !w.Value.TryGetTarget(out _)).Select(w => w.Key).ToList()) wrappers.Remove(dead);
            return created;
        }
    }
    public override bool Equals(object? obj) => obj is NativeObject o && o.identity == identity;
    public override int GetHashCode() => identity.GetHashCode();

    IntPtr Property(string name)
    {
        lock (properties)
        {
            if (properties.TryGetValue(name, out var known)) return known;
            if (!providerKnown)
            {
                providerKnown = true;
                if (Ccw.QueryInterface(Pointer, Iids.UI_Xaml_Data_ICustomPropertyProvider, out var p) >= 0) provider = p;
            }
            IntPtr property = IntPtr.Zero;
            if (provider != IntPtr.Zero)
            {
                var h = HString.Create(name);
                if (UI_Xaml_Data_ICustomPropertyProvider_Call.GetCustomProperty(provider, h, &property) < 0) property = IntPtr.Zero;
                HString.Delete(h);
            }
            if (Ccw.Tracing) Ccw.Log($"native object {Pointer:x} property {name}: provider {provider:x}, property {property:x}");
            return properties[name] = property;
        }
    }

    /* the application's XAML metadata (its IXamlMetadataProvider) knows every [Bindable] type, the component's too: the
     * member by the object's runtime class name, AddRef'd, or zero */
    readonly Dictionary<string, IntPtr> members = new();
    string? className;

    IntPtr Member(string name)
    {
        lock (members)
        {
            if (members.TryGetValue(name, out var known)) return known;
            if (className == null)
            {
                IntPtr h;
                className = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)Pointer)[4])(Pointer, &h) >= 0
                    ? HString.Read(h) : "";
                if (h != IntPtr.Zero) HString.Delete(h);
            }
            var member = className.Length > 0 ? NativeControls.XamlMember(className, name) : IntPtr.Zero;
            if (Ccw.Tracing) Ccw.Log($"native object {Pointer:x} ({className}) member {name}: {member:x}");
            return members[name] = member;
        }
    }

    public override bool TryGetMember(System.Dynamic.GetMemberBinder binder, out object? result)
    {
        result = null;
        if (Member(binder.Name) is var member && member != IntPtr.Zero)
        {
            IntPtr got;
            int status = UI_Xaml_Markup_IXamlMember_Call.GetValue(member, Pointer, &got);
            if (status < 0) { Ccw.Log($"binding {binder.Name}: GetValue {status:x8}"); return false; }
            result = Boxing.UnboxObject(got);
            if (got != IntPtr.Zero) Ccw.ComRelease(got);
            Read(binder.Name, result);
            return true;
        }
        var property = Property(binder.Name);
        if (property == IntPtr.Zero) return false;
        IntPtr value;
        int hr = UI_Xaml_Data_ICustomProperty_Call.GetValue(property, Pointer, &value);
        if (hr < 0) { Ccw.Log($"binding {binder.Name}: GetValue {hr:x8}"); return false; }
        result = Boxing.UnboxObject(value);
        if (value != IntPtr.Zero) Ccw.ComRelease(value);
        Read(binder.Name, result);
        return true;
    }

    /* what a binding got, for the trace: numbers and times as they are, of anything else the kind only */
    void Read(string name, object? value)
    {
        if (Ccw.Tracing) Ccw.Log($"native object {Pointer:x} {name} read: {(value is null ? "null" : value is TimeSpan or bool or int or double ? $"{value}" : value.GetType().Name)}");
    }

    public override bool TrySetMember(System.Dynamic.SetMemberBinder binder, object? value)
    {
        if (Member(binder.Name) is var member && member != IntPtr.Zero)
        {
            var b = Boxing.BoxObject(value);
            int status = UI_Xaml_Markup_IXamlMember_Call.SetValue(member, Pointer, b);
            if (b != IntPtr.Zero) Ccw.ComRelease(b);
            if (status < 0) { Ccw.Log($"binding {binder.Name}: SetValue {status:x8}"); return false; }
            return true;
        }
        var property = Property(binder.Name);
        if (property == IntPtr.Zero) return false;
        var boxed = Boxing.BoxObject(value);
        int hr = UI_Xaml_Data_ICustomProperty_Call.SetValue(property, Pointer, boxed);
        if (boxed != IntPtr.Zero) Ccw.ComRelease(boxed);
        if (hr < 0) { Ccw.Log($"binding {binder.Name}: SetValue {hr:x8}"); return false; }
        return true;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged
    {
        add
        {
            changed += value;
            if (subscribed) return;
            subscribed = true;
            if (Ccw.QueryInterface(Pointer, Iids.UI_Xaml_Data_INotifyPropertyChanged, out var notify) < 0) return;
            var iid = Iids.UI_Xaml_Data_PropertyChangedEventHandler;
            var handler = Ccw.Get(new NativeDelegate(iid, (_, args) =>
            {
                string name = "";
                if (args != IntPtr.Zero && Ccw.QueryInterface(args, Iids.UI_Xaml_Data_IPropertyChangedEventArgs, out var e) >= 0)
                {
                    IntPtr h;
                    if (UI_Xaml_Data_IPropertyChangedEventArgs_Call.get_PropertyName(e, &h) >= 0) { name = HString.Read(h); HString.Delete(h); }
                    Ccw.ComRelease(e);
                }
                if (Ccw.Tracing) Ccw.Log($"native object {Pointer:x} says {name} changed, handlers {changed?.GetInvocationList().Length ?? 0}");
                changed?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
            }), iid);
            long token;
            int hr = UI_Xaml_Data_INotifyPropertyChanged_Call.add_PropertyChanged(notify, handler, &token);
            if (hr < 0) Ccw.Log($"INotifyPropertyChanged.PropertyChanged: {hr:x8}");
            Ccw.ComRelease(handler);
            Ccw.ComRelease(notify);
        }
        remove { changed -= value; }
    }
}

/* the IInspectable that stands for DependencyProperty.UnsetValue */
sealed class UnsetValueObject : ShimObject
{
    public static readonly UnsetValueObject Instance = new();
    public override string RuntimeClassName => "Windows.UI.Xaml.DependencyProperty.UnsetValue";
}

/* XamlBindingHelper.SetPropertyFromTimeSpan: the binding code of compiled XAML sets a TimeSpan property with it */
public partial class UI_Xaml_Markup_XamlBindingHelper_Factory
{
    int IUI_Xaml_Markup_IXamlBindingHelperStatics_Abi.SetPropertyFromTimeSpan(IntPtr dependencyObject, IntPtr propertyToSet, long value)
    {
        Reflect.Call(this, "SetPropertyFromTimeSpan", [Boxing.UnboxObject(dependencyObject), Boxing.Unbox(propertyToSet), TimeSpan.FromTicks(value)]);
        return 0;
    }
}

static unsafe class Values
{
    /* the value of an IInspectable for a property of type target */
    public static object? ToUno(IntPtr p, Type target)
    {
        if (p == IntPtr.Zero) return null;
        if (Ccw.Unwrap(p) is UnsetValueObject) return Mux.DependencyProperty.UnsetValue;
        if (Shim.UnoOf(p) is { } uno) return uno;
        if (StructReference.Read(p, target) is { } structure) return structure;
        object? value;
        if (Ccw.QueryInterface(p, Iids.Foundation_IPropertyValue, out var pv) >= 0)
        {
            Ccw.ComRelease(pv);
            try { value = Boxing.UnboxObject(p); }
            catch (NotSupportedException) when (target.IsEnum)
            {
                /* an IReference<enum> box: get_Value is the first method after IInspectable's */
                int v;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)p)[6])(p, &v));
                value = v;
            }
            catch (NotSupportedException)
            {
                /* another box (an enum or struct of the application, OtherType): kept as it is, given back unchanged */
                return NativeObject.For(p);
            }
        }
        else if (target.IsEnum)
        {
            int v;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)p)[6])(p, &v));
            value = v;
        }
        else return NativeObject.For(p);
        return Convert(value, target);
    }

    internal static object? Convert(object? value, Type target)
    {
        if (value == null || target == typeof(object) || target.IsInstanceOfType(value)) return value;
        if (target.IsEnum && value is IConvertible) return Enum.ToObject(target, System.Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
        if (target.IsPrimitive && value is IConvertible)
        {
            try { return System.Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture); }
            /* a default of -1 for an unsigned property (the toolkit's GridSplitter): its bits, as native code would have it */
            catch (OverflowException) when (target == typeof(uint)) { return unchecked((uint)System.Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)); }
            catch (OverflowException) when (target == typeof(ulong)) { return unchecked((ulong)System.Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)); }
        }
        return value;
    }

    /* an AddRef'd IInspectable for a value */
    public static IntPtr ToAbi(object? value)
    {
        switch (value)
        {
        case null: return IntPtr.Zero;
        case NativeObject n: Ccw.ComAddRef(n.Pointer); return n.Pointer;
        case Enum e: return Boxing.Box(System.Convert.ToInt32(e, System.Globalization.CultureInfo.InvariantCulture));
        }
        if (ReferenceEquals(value, Mux.DependencyProperty.UnsetValue)) return Ccw.Get(UnsetValueObject.Instance);
        return Boxing.BoxObject(value);
    }
}

// ---- PropertyMetadata ----

public unsafe partial class UI_Xaml_PropertyMetadata
{
    /* as given by native code; the Uno metadata is made when the property is registered (its type known then) */
    internal IntPtr NativeDefault, NativeChanged, NativeCreateDefault;
    readonly ConcurrentDictionary<Type, Mux.PropertyMetadata> forType = new();

    internal void Set(IntPtr defaultValue, IntPtr changed, IntPtr createDefault)
    {
        foreach (var p in new[] { defaultValue, changed, createDefault }) if (p != IntPtr.Zero) Ccw.ComAddRef(p);
        NativeDefault = defaultValue; NativeChanged = changed; NativeCreateDefault = createDefault;
    }

    /* the Uno metadata of a property of type t registered with this metadata; property is filled in once known */
    internal Mux.PropertyMetadata ForUno(Type t, Func<UI_Xaml_DependencyProperty?> property)
    {
        if (UnoObject is Mux.PropertyMetadata existing && NativeDefault == IntPtr.Zero && NativeChanged == IntPtr.Zero &&
            NativeCreateDefault == IntPtr.Zero)
            return existing;
        return forType.GetOrAdd(t, type =>
        {
            Mux.PropertyChangedCallback? changed = NativeChanged == IntPtr.Zero ? null :
                (d, e) => DependencyProperties.RaiseChanged(NativeChanged, d, property(), e.OldValue, e.NewValue);
            Mux.PropertyMetadata m;
            if (NativeCreateDefault != IntPtr.Zero)
            {
                var create = NativeCreateDefault;
                m = Mux.PropertyMetadata.Create(() =>
                {
                    IntPtr v;
                    Marshal.ThrowExceptionForHR(UI_Xaml_CreateDefaultValueCallback_Call.Invoke(create, &v));
                    var value = Values.ToUno(v, type);
                    if (v != IntPtr.Zero) Ccw.ComRelease(v);
                    return value;
                }, changed);
            }
            else
            {
                var value = NativeDefault != IntPtr.Zero ? Values.ToUno(NativeDefault, type)
                          : NativeTypes.Zero(type);
                m = changed != null ? new Mux.PropertyMetadata(value, changed) : new Mux.PropertyMetadata(value);
            }
            UnoObject ??= m;
            return m;
        });
    }

    int IUI_Xaml_IPropertyMetadata_Abi.get_DefaultValue(IntPtr* result)
    {
        if (NativeDefault != IntPtr.Zero) { Ccw.ComAddRef(NativeDefault); *result = NativeDefault; return 0; }
        *result = Values.ToAbi((UnoObject as Mux.PropertyMetadata)?.DefaultValue);
        return 0;
    }

    int IUI_Xaml_IPropertyMetadata_Abi.get_CreateDefaultValueCallback(IntPtr* result)
    {
        if (NativeCreateDefault != IntPtr.Zero) Ccw.ComAddRef(NativeCreateDefault);
        *result = NativeCreateDefault;
        return 0;
    }
}

public unsafe partial class UI_Xaml_PropertyMetadata_Factory
{
    static int Make(IntPtr defaultValue, IntPtr changed, IntPtr createDefault, IntPtr outer, IntPtr* inner, IntPtr* result)
    {
        var m = new UI_Xaml_PropertyMetadata();
        m.Set(defaultValue, changed, createDefault);
        return Shim.Compose(m, outer, inner, result);
    }

    int IUI_Xaml_IPropertyMetadataFactory_Abi.CreateInstanceWithDefaultValue(IntPtr defaultValue, IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Make(defaultValue, IntPtr.Zero, IntPtr.Zero, outer, inner, result);
    int IUI_Xaml_IPropertyMetadataFactory_Abi.CreateInstanceWithDefaultValueAndCallback(IntPtr defaultValue, IntPtr changed, IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Make(defaultValue, changed, IntPtr.Zero, outer, inner, result);
    int IUI_Xaml_IPropertyMetadataStatics_Abi.CreateWithDefaultValue(IntPtr defaultValue, IntPtr* result) =>
        Make(defaultValue, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, null, result);
    int IUI_Xaml_IPropertyMetadataStatics_Abi.CreateWithDefaultValueAndCallback(IntPtr defaultValue, IntPtr changed, IntPtr* result) =>
        Make(defaultValue, changed, IntPtr.Zero, IntPtr.Zero, null, result);
    int IUI_Xaml_IPropertyMetadataStatics_Abi.CreateWithFactory(IntPtr create, IntPtr* result) =>
        Make(IntPtr.Zero, IntPtr.Zero, create, IntPtr.Zero, null, result);
    int IUI_Xaml_IPropertyMetadataStatics_Abi.CreateWithFactoryAndCallback(IntPtr create, IntPtr changed, IntPtr* result) =>
        Make(IntPtr.Zero, changed, create, IntPtr.Zero, null, result);
}

/* new FontFamily(name): Uno's FontFamily of that name (composable) */
public unsafe partial class UI_Xaml_Media_FontFamily_Factory
{
    int IUI_Xaml_Media_IFontFamilyFactory_Abi.CreateInstanceWithName(IntPtr familyName, IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Shim.Compose(new UI_Xaml_Media_FontFamily { UnoObject = new Mux.Media.FontFamily(PackageUri.Map(HString.Read(familyName)) ?? HString.Read(familyName)) },
                     outer, inner, result);
}

/* new PropertyPath(path): Uno's PropertyPath of that path */
public unsafe partial class UI_Xaml_PropertyPath_Factory
{
    int IUI_Xaml_IPropertyPathFactory_Abi.CreateInstance(IntPtr path, IntPtr* result)
    {
        *result = Ccw.Get(Shim.For(new Mux.PropertyPath(HString.Read(path))), Iids.UI_Xaml_IPropertyPath);
        return 0;
    }
}

/* Style.TargetType: the type as the application names it */
public unsafe partial class UI_Xaml_Style
{
    int IUI_Xaml_IStyle_Abi.get_TargetType(TypeName* result)
    {
        *result = NativeObjects.ToTypeName(((Mux.Style)UnoObject!).TargetType);
        return 0;
    }
    int IUI_Xaml_IStyle_Abi.put_TargetType(TypeName value)
    {
        ((Mux.Style)UnoObject!).TargetType = NativeTypes.For(value);
        return 0;
    }
}

/* new PropertyChangedEventArgs(name): what an application's INotifyPropertyChanged raises (C++/CX view models make
 * one for every property they change); composable */
public unsafe partial class UI_Xaml_Data_PropertyChangedEventArgs
{
    public string PropertyName { get; init; } = "";

    /* the generated body asks the Uno object, which this class has not: every name read as empty, which a binding takes
     * for "all properties" and a handler comparing names ignores */
    int IUI_Xaml_Data_IPropertyChangedEventArgs_Abi.get_PropertyName(IntPtr* result) { *result = HString.Create(PropertyName); return 0; }
}

public unsafe partial class UI_Xaml_Data_PropertyChangedEventArgs_Factory
{
    int IUI_Xaml_Data_IPropertyChangedEventArgsFactory_Abi.CreateInstance(IntPtr name, IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Shim.Compose(new UI_Xaml_Data_PropertyChangedEventArgs { PropertyName = HString.Read(name) ?? "" }, outer, inner, result);
}

/* new ItemIndexRange(first, length): a list's selected ranges (composable) */
public unsafe partial class UI_Xaml_Data_ItemIndexRange_Factory
{
    int IUI_Xaml_Data_IItemIndexRangeFactory_Abi.CreateInstance(int firstIndex, uint length, IntPtr outer, IntPtr* inner, IntPtr* result) =>
        Shim.Compose(new UI_Xaml_Data_ItemIndexRange { UnoObject = new Mux.Data.ItemIndexRange(firstIndex, length) }, outer, inner, result);
}

// ---- DependencyProperty ----

public unsafe partial class UI_Xaml_DependencyProperty
{
    internal Type PropertyType = typeof(object);
    internal UI_Xaml_PropertyMetadata? NativeMetadata;
    internal Mux.DependencyProperty Uno => (Mux.DependencyProperty)UnoObject!;

    int IUI_Xaml_IDependencyProperty_Abi.GetMetadata(TypeName forType, IntPtr* result)
    {
        if (NativeMetadata != null) { *result = Ccw.Get(NativeMetadata, Iids.UI_Xaml_IPropertyMetadata); return 0; }
        var m = Uno.GetMetadata(NativeTypes.For(forType));
        *result = m != null && Shim.TryFor(m) is { } shim ? Ccw.Get(shim, Iids.UI_Xaml_IPropertyMetadata) : IntPtr.Zero;
        return 0;
    }
}

public unsafe partial class UI_Xaml_DependencyProperty_Factory
{
    int IUI_Xaml_IDependencyPropertyStatics_Abi.get_UnsetValue(IntPtr* result)
    {
        *result = Ccw.Get(UnsetValueObject.Instance);
        return 0;
    }

    int IUI_Xaml_IDependencyPropertyStatics_Abi.Register(IntPtr name, TypeName propertyType, TypeName ownerType, IntPtr metadata, IntPtr* result) =>
        DependencyProperties.Register(name, propertyType, ownerType, metadata, false, result);

    int IUI_Xaml_IDependencyPropertyStatics_Abi.RegisterAttached(IntPtr name, TypeName propertyType, TypeName ownerType, IntPtr metadata, IntPtr* result) =>
        DependencyProperties.Register(name, propertyType, ownerType, metadata, true, result);
}

public unsafe partial class UI_Xaml_DependencyPropertyChangedEventArgs
{
    internal UI_Xaml_DependencyProperty? Property;
    internal object? OldValue, NewValue;

    int IUI_Xaml_IDependencyPropertyChangedEventArgs_Abi.get_Property(IntPtr* result)
    {
        *result = Property != null ? Ccw.Get(Property, Iids.UI_Xaml_IDependencyProperty) : IntPtr.Zero;
        return 0;
    }
    int IUI_Xaml_IDependencyPropertyChangedEventArgs_Abi.get_OldValue(IntPtr* result) { *result = Values.ToAbi(OldValue); return 0; }
    int IUI_Xaml_IDependencyPropertyChangedEventArgs_Abi.get_NewValue(IntPtr* result) { *result = Values.ToAbi(NewValue); return 0; }
}

static unsafe class DependencyProperties
{
    /* the properties registered here, by owner type and name (the stand-in of an application control finds its
     * properties here for Uno's XAML reader) */
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type Owner, string Name), Mux.DependencyProperty> Registered = new();
    static int duplicates;

    public static int Register(IntPtr name, TypeName propertyType, TypeName ownerType, IntPtr metadata, bool attached, IntPtr* result)
    {
        var n = HString.Read(name);
        var pt = NativeTypes.For(propertyType);
        var ot = NativeTypes.For(ownerType);
        UI_Xaml_PropertyMetadata? md = null;
        if (metadata != IntPtr.Zero && (md = Ccw.Unwrap(metadata) as UI_Xaml_PropertyMetadata) == null)
            return unchecked((int)0x80070057);   /* E_INVALIDARG: metadata of another implementation */
        UI_Xaml_DependencyProperty? shim = null;
        Mux.DependencyProperty dp;
        /* Registering a name an owner already has gives a new, distinct property on Windows (S_OK each time, plain and
         * attached; host probe for BNPAD-24: Snipping Tool registers AnimatedGradientBorderBrush.IsLoading twice). Uno
         * keeps one property per owner and name, so a repeat is registered with Uno under a private name: native code
         * only holds the object. The first registration stays the one found by name. */
        var duplicate = Registered.ContainsKey((ot, n));
        var unoName = duplicate ? $"{n}\u0001{Interlocked.Increment(ref duplicates)}" : n;
        try
        {
            var unoMetadata = md?.ForUno(pt, () => shim);
            dp = attached ? Mux.DependencyProperty.RegisterAttached(unoName, pt, ot, unoMetadata)
                          : Mux.DependencyProperty.Register(unoName, pt, ot, unoMetadata);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"{HString.Read(ownerType.Name)}.{n} ({HString.Read(propertyType.Name)}, " +
                                                $"kind {propertyType.Kind}): {e.Message}", e);
        }
        shim = new UI_Xaml_DependencyProperty { UnoObject = dp, PropertyType = pt, NativeMetadata = md };
        Ccw.Wrap(dp, () => shim);
        if (!attached && UnoOwn(HString.Read(ownerType.Name), n) is { } own) unoOwn.AddOrUpdate(shim, new(own.Owner, own.Property));
        if (duplicate) Ccw.Trace($"property {HString.Read(ownerType.Name)}.{n} registered again: a new property");
        else Registered[(ot, n)] = dp;
        Ccw.Trace($"{(attached ? "attached " : "")}property {HString.Read(ownerType.Name)}.{n} ({HString.Read(propertyType.Name)})");
        *result = Ccw.Get(shim, Iids.UI_Xaml_IDependencyProperty);
        return 0;
    }

    /* The elements of WinUI 2 on a page are Uno's objects, but the factory of their class is that of the package's WinUI 2 library
     * (combase asks no other), which registers the properties once more: NavigationView.SettingsItemProperty is none that Uno's
     * NavigationView has. On an object of Uno's class such a property means Uno's of that name; the library's own objects keep theirs.
     * (Media Player waits for its settings item with a callback on that property.) */
    sealed record Own(Type Owner, Mux.DependencyProperty Property);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UI_Xaml_DependencyProperty, Own> unoOwn = new();

    static Own? UnoOwn(string owner, string name)
    {
        if (!owner.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal)) return null;
        var comma = owner.IndexOf(',');
        var type = typeof(Mux.UIElement).Assembly.GetType(comma > 0 ? owner[..comma].Trim() : owner);
        return type?.GetProperty(name + "Property", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is Mux.DependencyProperty dp ? new(type, dp) : null;
    }

    /* the property as it is meant on an object */
    public static UI_Xaml_DependencyProperty Of(IntPtr dp, Mux.DependencyObject on)
    {
        var s = Of(dp);
        if (!unoOwn.TryGetValue(s, out var own) || !own.Owner.IsInstanceOfType(on)) return s;
        return new UI_Xaml_DependencyProperty
        {
            UnoObject = own.Property,
            PropertyType = typeof(Mux.DependencyProperty).GetProperty("Type", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(own.Property) as Type ?? typeof(object),
        };
    }

    /* the shim of a DependencyProperty: one registered here, or one of Uno's (type from its registration) */
    public static UI_Xaml_DependencyProperty Of(IntPtr dp)
    {
        var s = Ccw.Unwrap(dp) as UI_Xaml_DependencyProperty ?? throw new ArgumentException("not a dependency property");
        if (s.PropertyType == typeof(object) && s.UnoObject is Mux.DependencyProperty p &&
            typeof(Mux.DependencyProperty).GetProperty("Type", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(p) is Type t)
            s.PropertyType = t;
        return s;
    }

    /* PropertyChangedCallback(d, e) into native code: d is the native object (the application's own when composed) */
    public static void RaiseChanged(IntPtr callback, Mux.DependencyObject d, UI_Xaml_DependencyProperty? property, object? oldValue, object? newValue)
    {
        try
        {
            if (Shim.TryFor(d) is not { } target) { Ccw.Log($"property changed on {d.GetType().Name}: no shim"); return; }
            var o = Ccw.Get(target, Iids.UI_Xaml_IDependencyObject);
            var args = new UI_Xaml_DependencyPropertyChangedEventArgs { Property = property, OldValue = oldValue, NewValue = newValue };
            var a = Ccw.Get(args, Iids.UI_Xaml_IDependencyPropertyChangedEventArgs);
            int hr = UI_Xaml_PropertyChangedCallback_Call.Invoke(callback, o, a);
            if (hr < 0) Ccw.Log($"property changed callback returned {hr:x8}");
            Ccw.ComRelease(a);
            Ccw.ComRelease(o);
        }
        catch (Exception e) { Ccw.Log($"property changed callback failed: {e}"); }
    }
}

// ---- DependencyObject ----

public unsafe partial class UI_Xaml_DependencyObject
{
    Mux.DependencyObject Do => (Mux.DependencyObject)UnoObject!;

    /* the CoreDispatcher of the view's thread (Wine's, as Window.Dispatcher gives): every element lives on that thread;
     * null without a view */
    int IUI_Xaml_IDependencyObject_Abi.get_Dispatcher(IntPtr* result)
    {
        /* the CoreWindow's dispatcher: the program's, or in an island the islands thread's hidden one */
        *result = IntPtr.Zero;
        var window = FrameworkView.CoreWindow != IntPtr.Zero ? FrameworkView.CoreWindow : Islands.CoreWindow;
        if (window == IntPtr.Zero) return 0;
        return UI_Core_ICoreWindow_Call.get_Dispatcher(window, result);
    }

    int IUI_Xaml_IDependencyObject_Abi.GetValue(IntPtr dp, IntPtr* result)
    {
        var p = DependencyProperties.Of(dp, Do);
        var value = Do.GetValue(p.Uno);
        *result = Values.ToAbi(value);
        if (Ccw.Calls) Ccw.Log($"GetValue {typeof(Mux.DependencyProperty).GetProperty("Name", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(p.Uno)} ({p.PropertyType.Name}) of {Do.GetType().Name} {(Do as Microsoft.UI.Xaml.FrameworkElement)?.Name}: {value?.GetType().Name ?? "null"} -> {*result:x}");
        return 0;
    }

    int IUI_Xaml_IDependencyObject_Abi.SetValue(IntPtr dp, IntPtr value)
    {
        var p = DependencyProperties.Of(dp, Do);
        var local = Values.ToUno(value, p.PropertyType);
        if (Ccw.Calls) Ccw.Log($"SetValue {typeof(Mux.DependencyProperty).GetProperty("Name", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(p.Uno)} ({p.PropertyType.Name}) of {Do.GetType().Name} {(Do as Microsoft.UI.Xaml.FrameworkElement)?.Name}: {local?.GetType().Name ?? "null"} {(local is ValueType or string ? local : local is NativeObject n && NativeControls.SizeOf(n.Pointer) is >= 0 and var size ? $"{n.Pointer:x} with {size} items" : "")}, was {(Equals(Do.ReadLocalValue(p.Uno), local) ? "the same" : "another")}");
        LocalValues.Replace(Do, p.Uno);
        Do.SetValue(p.Uno, local);
        return 0;
    }

    int IUI_Xaml_IDependencyObject_Abi.ClearValue(IntPtr dp) { Do.ClearValue(DependencyProperties.Of(dp, Do).Uno); return 0; }

    int IUI_Xaml_IDependencyObject_Abi.ReadLocalValue(IntPtr dp, IntPtr* result)
    {
        *result = Values.ToAbi(Do.ReadLocalValue(DependencyProperties.Of(dp, Do).Uno));
        return 0;
    }

    int IUI_Xaml_IDependencyObject_Abi.GetAnimationBaseValue(IntPtr dp, IntPtr* result)
    {
        *result = Values.ToAbi(Do.GetAnimationBaseValue(DependencyProperties.Of(dp, Do).Uno));
        return 0;
    }

    int IUI_Xaml_IDependencyObject2_Abi.RegisterPropertyChangedCallback(IntPtr dp, IntPtr callback, long* result)
    {
        var p = DependencyProperties.Of(dp);
        Ccw.ComAddRef(callback);
        /* the callback gets the property it was registered with */
        *result = Do.RegisterPropertyChangedCallback(DependencyProperties.Of(dp, Do).Uno, (sender, property) =>
        {
            if (Shim.TryFor(sender) is not { } s) return;
            var o = Ccw.Get(s, Iids.UI_Xaml_IDependencyObject);
            var d = Ccw.Get(p, Iids.UI_Xaml_IDependencyProperty);
            int hr = UI_Xaml_DependencyPropertyChangedCallback_Call.Invoke(callback, o, d);
            if (hr < 0) Ccw.Log($"property changed callback returned {hr:x8}");
            Ccw.ComRelease(d);
            Ccw.ComRelease(o);
        });
        return 0;
    }

    int IUI_Xaml_IDependencyObject2_Abi.UnregisterPropertyChangedCallback(IntPtr dp, long token)
    {
        Do.UnregisterPropertyChangedCallback(DependencyProperties.Of(dp, Do).Uno, token);
        return 0;
    }
}
