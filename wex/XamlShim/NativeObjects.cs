// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The application's own objects that are not XAML elements (a converter in <Page.Resources>): their stand-in derives
// from NativeStandInObject, which forwards the interfaces Uno calls on such objects to the application's object.
// Implemented: IValueConverter (Convert, ConvertBack).
using System.Runtime.InteropServices;

namespace XamlShim.Abi;

[System.ComponentModel.TypeConverter(typeof(NativeValueConverter))]
public class NativeStandInObject : Microsoft.UI.Xaml.Data.IValueConverter
{
    /* the connection id of such an object in a page (XbfLoader): it is no DependencyObject, so XamlConnection.Id cannot be set on it */
    public string WexConnection { get => ""; set => XamlConnection.Record(this, value); }

    public object? Convert(object? value, Type targetType, object? parameter, string language) =>
        NativeObjects.Convert(this, value, targetType, parameter, language, back: false);

    public object? ConvertBack(object? value, Type targetType, object? parameter, string language) =>
        NativeObjects.Convert(this, value, targetType, parameter, language, back: true);
}

/* the application's Windows.UI.Xaml.Input.ICommand as the .NET ICommand Uno's Command properties take;
 * CanExecuteChanged is relayed from the application's event once something listens */
public sealed unsafe class NativeCommand : System.Windows.Input.ICommand, IDisposable
{
    public readonly IntPtr Pointer;       /* the application's ICommand, AddRef'd */
    EventHandler? changed;
    bool subscribed;

    public NativeCommand(IntPtr command) { Pointer = command; }
    ~NativeCommand() { Ccw.ComRelease(Pointer); }
    public void Dispose() { GC.SuppressFinalize(this); Ccw.ComRelease(Pointer); }   /* for one that was made for a single call */
    public override string ToString() => NativeObjects.Text(Pointer);

    public event EventHandler? CanExecuteChanged
    {
        add
        {
            changed += value;
            if (subscribed) return;
            subscribed = true;
            /* EventHandler<Object> */
            var iid = PInterface.Iid("pinterface({9de1c535-6ae1-11e0-84e1-18a905bcc53f};cinterface(IInspectable))");
            var handler = Ccw.Get(new NativeDelegate(iid, (_, _) => changed?.Invoke(this, EventArgs.Empty)), iid);
            long token;
            int hr = UI_Xaml_Input_ICommand_Call.add_CanExecuteChanged(Pointer, handler, &token);
            if (hr < 0) Ccw.Log($"ICommand.CanExecuteChanged: {hr:x8}");
            Ccw.ComRelease(handler);
        }
        remove { changed -= value; }
    }

    public bool CanExecute(object? parameter)
    {
        var p = Boxing.BoxObject(parameter);
        byte result;
        int hr = UI_Xaml_Input_ICommand_Call.CanExecute(Pointer, p, &result);
        if (p != IntPtr.Zero) Ccw.ComRelease(p);
        if (Ccw.Tracing) Ccw.Log($"ICommand.CanExecute({parameter?.GetType().Name ?? "null"}): {hr:x8}, {result}");
        return hr >= 0 && result != 0;
    }

    public void Execute(object? parameter)
    {
        var p = Boxing.BoxObject(parameter);
        int hr = UI_Xaml_Input_ICommand_Call.Execute(Pointer, p);
        if (p != IntPtr.Zero) Ccw.ComRelease(p);
        if (hr < 0 || Ccw.Tracing) Ccw.Log($"ICommand.Execute({parameter?.GetType().Name ?? "null"}): {hr:x8}");
    }
}

public static unsafe class NativeObjects
{
    static readonly Dictionary<Type, string> primitives = new()
    {
        [typeof(bool)] = "Boolean", [typeof(char)] = "Char16", [typeof(byte)] = "UInt8", [typeof(short)] = "Int16",
        [typeof(ushort)] = "UInt16", [typeof(int)] = "Int32", [typeof(uint)] = "UInt32", [typeof(long)] = "Int64",
        [typeof(ulong)] = "UInt64", [typeof(float)] = "Single", [typeof(double)] = "Double", [typeof(string)] = "String",
        [typeof(object)] = "Object", [typeof(Guid)] = "Guid",
    };

    /* the TypeName of a type as the application knows it (HSTRING owned by the caller) */
    public static TypeName ToTypeName(Type? t)
    {
        if (t == null) return new TypeName { Name = HString.Create("Object"), Kind = 0 };
        if (primitives.TryGetValue(t, out var p)) return new TypeName { Name = HString.Create(p), Kind = 0 };
        if (NativeTypes.NativeName(t) is { } native) return new TypeName { Name = HString.Create(native), Kind = 2 };
        if (NativeTypes.ProjectedName(t) is { } windows) return new TypeName { Name = HString.Create(windows), Kind = 1 };
        var full = t.FullName ?? t.Name;
        if (full.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) && t.Assembly == typeof(Microsoft.UI.Xaml.UIElement).Assembly)
            return new TypeName { Name = HString.Create("Windows.UI.Xaml." + full["Microsoft.UI.Xaml.".Length..]), Kind = 1 };
        return new TypeName { Name = HString.Create(full), Kind = t.Assembly.IsDynamic ? 2 : 1 };
    }

    static readonly Guid IID_IStringable = new("96369f54-8eb6-48f0-abce-c1b211e627c3");

    /* what the method at SLOT (no arguments, one string) of the object's interface IID says; null without the interface, "" when it fails */
    static string? Said(IntPtr p, Guid iid, int slot)
    {
        if (Ccw.QueryInterface(p, iid, out var asked) < 0) return null;
        IntPtr h = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)asked)[slot])(asked, &h);
        Ccw.ComRelease(asked);
        var text = hr < 0 ? "" : HString.Read(h);
        if (h != IntPtr.Zero) HString.Delete(h);
        return text;
    }

    /* the text of an application's object where it is shown without a template or named for a screen reader, in the order of WinUI's public source
     * (StringValueConverter::Convert and FrameworkElement::GetStringFromObject): its ICustomPropertyProvider's, its IStringable's, its runtime class
     * name. Uno has one ToString for both, WinUI asks IStringable for names only. Never the name of the shim's wrapper. */
    public static string Text(IntPtr p) => p == IntPtr.Zero ? ""
        : Said(p, Iids.UI_Xaml_Data_ICustomPropertyProvider, 8) ?? Said(p, IID_IStringable, 6) ?? Said(p, Ccw.IID_IInspectable, 4) ?? "";

    /* for the log: a value as it is, of an object only the class. Its own text would be a call into the application. */
    internal static string ForLog(object? value) => value is null ? "null" : value is string or ValueType ? $"{value}" : value.GetType().Name;

    /* for the log: the text of an application's object (IStringable, as .NET has it), or the number of a boxed enumeration
     * (IReference<Enum>) with its type, or nothing */
    static string Number(IntPtr boxed)
    {
        IntPtr h;
        if (boxed != IntPtr.Zero && Said(boxed, IID_IStringable, 6) is { } text) return text.Length == 0 ? "" : $" \"{(text.Length > 60 ? text[..60] : text)}\"";
        if (boxed == IntPtr.Zero || Ccw.QueryInterface(boxed, Ccw.IID_IInspectable, out var inspectable) < 0) return "";
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)inspectable)[4])(inspectable, &h);
        Ccw.ComRelease(inspectable);
        if (hr < 0) return "";
        var name = HString.Read(h);
        HString.Delete(h);
        const string prefix = "Windows.Foundation.IReference`1<";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return name.Length > 0 ? " " + name : "";
        name = name[prefix.Length..^1];
        if (Ccw.QueryInterface(boxed, PInterface.Iid("pinterface({61c17706-2d65-11e0-9ae8-d48564015472};enum(" + name + ";i4))"), out var reference) < 0) return " " + name;
        int number;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)reference)[6])(reference, &number);
        Ccw.ComRelease(reference);
        return hr < 0 ? " " + name : $" {name} {number}";
    }

    public static object? Convert(object self, object? value, Type targetType, object? parameter, string language, bool back)
    {
        var native = NativeControls.NativeOf(self);
        if (native == IntPtr.Zero || Ccw.QueryInterface(native, Iids.UI_Xaml_Data_IValueConverter, out var converter) < 0)
        {
            Ccw.Log($"{self.GetType().FullName}: not a value converter");
            return value;
        }
        IntPtr v = IntPtr.Zero, prm = IntPtr.Zero, lang = IntPtr.Zero, result = IntPtr.Zero;
        var type = ToTypeName(targetType);
        try
        {
            v = Boxing.BoxObject(value);
            prm = Boxing.BoxObject(parameter);
            lang = HString.Create(language ?? "");
            int hr = back ? UI_Xaml_Data_IValueConverter_Call.ConvertBack(converter, v, type, prm, lang, &result)
                          : UI_Xaml_Data_IValueConverter_Call.Convert(converter, v, type, prm, lang, &result);
            Marshal.ThrowExceptionForHR(hr);
            var converted = Boxing.UnboxObject(result);
            /* an enumeration (Visibility) comes boxed as its underlying integer */
            var target = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (converted != null && target.IsEnum && converted.GetType() != target)
            {
                if (converted is Enum other) converted = Enum.ToObject(target, System.Convert.ToInt64(other, System.Globalization.CultureInfo.InvariantCulture));
                else if (converted.GetType().IsPrimitive) converted = Enum.ToObject(target, converted);
                /* a boxed enumeration of the framework (IReference<Visibility>, which a C++/CX converter returns) */
                else if (converted is NativeObject boxed && target.FullName is { } enumName && enumName.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) &&
                         Ccw.QueryInterface(boxed.Pointer, PInterface.Iid("pinterface({61c17706-2d65-11e0-9ae8-d48564015472};enum(Windows.UI.Xaml." +
                                                                        enumName["Microsoft.UI.Xaml.".Length..] + ";i4))"), out var reference) >= 0)
                {
                    int number;
                    int got = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)reference)[6])(reference, &number);
                    Ccw.ComRelease(reference);
                    converted = got >= 0 ? Enum.ToObject(target, number) : Microsoft.UI.Xaml.DependencyProperty.UnsetValue;
                }
                else { Ccw.Log($"{self.GetType().Name}.Convert returned {converted.GetType().FullName} for {target.Name}"); converted = Microsoft.UI.Xaml.DependencyProperty.UnsetValue; }
            }
            if (Ccw.Calls) Ccw.Log($"{self.GetType().Name}.{(back ? "ConvertBack" : "Convert")}({value ?? "null"} {value?.GetType().Name}{Number(v)}, parameter {parameter?.GetType().Name ?? "null"}{Number(prm)}) -> {converted ?? "null"} {converted?.GetType().Name} for {targetType.Name}");
            return converted;
        }
        catch (Exception e)
        {
            Ccw.Log($"{self.GetType().FullName}.{(back ? "ConvertBack" : "Convert")}({value?.GetType().Name ?? "null"} {(v == IntPtr.Zero ? "empty" : "given")}, " +
                    $"parameter {parameter?.GetType().Name ?? "null"} {(prm == IntPtr.Zero ? "empty" : "given")}) for {targetType.Name}: {e.Message}");
            return null;
        }
        finally
        {
            if (v != IntPtr.Zero) Ccw.ComRelease(v);
            if (prm != IntPtr.Zero) Ccw.ComRelease(prm);
            if (result != IntPtr.Zero) Ccw.ComRelease(result);
            HString.Delete(lang);
            HString.Delete(type.Name);
            Ccw.ComRelease(converter);
        }
    }
}
