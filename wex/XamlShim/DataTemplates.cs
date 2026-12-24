// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// DataTemplate.SetExtensionInstance / GetExtensionInstance: the application's compiled x:Bind of a DataTemplate hands its
// bindings object to the template's root element. Uno has no such property; the object is only remembered (the application's
// own DataContextChanged handler on the root, which it registers when connected, updates the bindings).
using System.Runtime.CompilerServices;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_DataTemplate_Factory
{
    sealed class Holder(IntPtr pointer)
    {
        public readonly IntPtr Pointer = pointer;
        ~Holder() { Ccw.ComRelease(Pointer); }
    }

    static readonly ConditionalWeakTable<object, Holder> extensions = new();

    int IUI_Xaml_IDataTemplateStatics2_Abi.SetExtensionInstance(IntPtr element, IntPtr value)
    {
        if (Boxing.Unbox(element) is not { } target) return unchecked((int)0x80070057);
        extensions.Remove(target);
        if (value != IntPtr.Zero)
        {
            Ccw.ComAddRef(value);
            extensions.Add(target, new Holder(value));
        }
        return 0;
    }

    int IUI_Xaml_IDataTemplateStatics2_Abi.GetExtensionInstance(IntPtr element, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(element) is { } target && extensions.TryGetValue(target, out var holder))
        {
            Ccw.ComAddRef(holder.Pointer);
            *result = holder.Pointer;
        }
        return 0;
    }
}

/* XamlBindingHelper.Set/GetDataTemplateComponent: the same for the application's IDataTemplateComponent of a root element */
public unsafe partial class UI_Xaml_Markup_XamlBindingHelper_Factory
{
    sealed class Holder(IntPtr pointer)
    {
        public readonly IntPtr Pointer = pointer;
        ~Holder() { Ccw.ComRelease(Pointer); }
    }

    static readonly ConditionalWeakTable<object, Holder> components = new();

    int IUI_Xaml_Markup_IXamlBindingHelperStatics_Abi.SetDataTemplateComponent(IntPtr element, IntPtr value)
    {
        if (Boxing.Unbox(element) is not { } target) return unchecked((int)0x80070057);
        components.Remove(target);
        if (value != IntPtr.Zero)
        {
            Ccw.ComAddRef(value);
            components.Add(target, new Holder(value));
        }
        return 0;
    }

    /* x:Bind's conversion of a value to a property's type (a string to a Thickness, a brush or a key, a boxed number): Uno's */
    int IUI_Xaml_Markup_IXamlBindingHelperStatics_Abi.ConvertValue(TypeName type, IntPtr value, IntPtr* result)
    {
        var target = type.Kind == 1 && NativeTypes.SystemEnum(HString.Read(type.Name)) is { } system ? system : NativeTypes.For(type);
        object? given = Boxing.Unbox(value), converted;
        try
        {
            /* Uno has no text as an address (x:Bind of a HyperlinkButton's NavigateUri); a relative one is the package's */
            converted = HString.Read(type.Name) is "Windows.Foundation.Uri" or "System.Uri" && given is string address
                ? Uri.TryCreate(address, UriKind.Absolute, out var absolute) ? absolute : new Uri("ms-appx:///" + address.TrimStart('/'))
                : Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(target, given!);
        }
        catch (Exception e) when (e is not NotImplementedException)
        {
            Ccw.Log($"ConvertValue {HString.Read(type.Name)} ({target.Name}) from {given?.GetType().Name ?? "null"} \"{(given is string s ? s : "")}\": {e.GetType().Name}");
            throw;
        }
        Ccw.Trace($"ConvertValue {HString.Read(type.Name)} ({target.Name}): {converted?.GetType().Name ?? "null"}");
        *result = Boxing.Box(converted);
        return 0;
    }

    int IUI_Xaml_Markup_IXamlBindingHelperStatics_Abi.GetDataTemplateComponent(IntPtr element, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (Boxing.Unbox(element) is { } target && components.TryGetValue(target, out var holder))
        {
            Ccw.ComAddRef(holder.Pointer);
            *result = holder.Pointer;
        }
        return 0;
    }
}

/* XamlMarkupHelper.UnloadObject and FindName: x:Load (the Calculator's modes). XamlReader builds every element at once, so
 * an unloaded element is collapsed, and FindName brings it back with the visibility it had */
public unsafe partial class UI_Xaml_Markup_XamlMarkupHelper_Factory
{
    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> Unloaded = new();

    int IUI_Xaml_Markup_IXamlMarkupHelperStatics_Abi.UnloadObject(IntPtr element)
    {
        if (Boxing.Unbox(element) is Microsoft.UI.Xaml.UIElement target)
        {
            Unloaded.Remove(target);
            Unloaded.Add(target, target.Visibility);
            target.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            if (Ccw.Calls) Ccw.Log($"UnloadObject: {target.GetType().Name} {(target as Microsoft.UI.Xaml.FrameworkElement)?.Name} collapsed");
        }
        return 0;
    }
}

/* XamlReader.Load for the application (an item template built from a string, BXAML-43): Uno's reader, the one XbfLoader
 * uses for compiled pages; the object it builds is handed out as its wrapper */
public unsafe partial class UI_Xaml_Markup_XamlReader_Factory
{
    /* E_XAML_PARSE_FAILED: what Windows returns for markup it cannot read (review nit) */
    const int E_XAML_PARSE_FAILED = unchecked((int)0x802B000A);

    int IUI_Xaml_Markup_IXamlReaderStatics_Abi.Load(IntPtr xaml, IntPtr* result)
    {
        object built;
        var text = HString.Read(xaml);
        try
        {
            /* the stand-ins of the application's types in it */
            try { NativeControls.Prepare(System.Xml.Linq.XElement.Parse(text)); }
            catch (System.Xml.XmlException) { }   /* the reader says what is wrong */
            built = Microsoft.UI.Xaml.Markup.XamlReader.Load(text);
        }
        catch (Exception e)
        {
            *result = IntPtr.Zero;
            Ccw.Log($"XamlReader.Load failed: {e.GetType().Name} {e.Message}");
            return E_XAML_PARSE_FAILED;
        }
        if (Ccw.Calls) Ccw.Log($"XamlReader.Load: {built?.GetType().Name ?? "null"}");
        *result = Boxing.BoxObject(built);
        return 0;
    }

    /* Uno checks no templates while loading: the same as Load */
    int IUI_Xaml_Markup_IXamlReaderStatics_Abi.LoadWithInitialTemplateValidation(IntPtr xaml, IntPtr* result) =>
        ((IUI_Xaml_Markup_IXamlReaderStatics_Abi)this).Load(xaml, result);
}

public unsafe partial class UI_Xaml_FrameworkElement
{
    int IUI_Xaml_IFrameworkElement_Abi.put_Width(double value)
    {
        Reflect.Set(this, "Width", value);
        if (Ccw.Calls) Ccw.Log($"put_Width {UnoObject?.GetType().Name} {(UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name} = {value}");
        return 0;
    }
    int IUI_Xaml_IFrameworkElement_Abi.put_Height(double value)
    {
        Reflect.Set(this, "Height", value);
        if (Ccw.Calls) Ccw.Log($"put_Height {UnoObject?.GetType().Name} {(UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name} = {value}");
        return 0;
    }

    int IUI_Xaml_IFrameworkElement_Abi.get_DataContext(IntPtr* result)
    {
        var value = Reflect.Get(this, "DataContext");
        *result = Boxing.BoxObject(value);
        if (Ccw.Calls) Ccw.Log($"get_DataContext of {UnoObject?.GetType().Name} {(UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name}: {value?.GetType().Name ?? "null"} -> {*result:x}");
        return 0;
    }

    int IUI_Xaml_IFrameworkElement_Abi.FindName(IntPtr name, IntPtr* result)
    {
        var text = HString.Read(name);
        var found = Reflect.Call(this, "FindName", new object?[] { text });
        /* an x:Load="False" element is realized now (DeferredLoad) */
        if (found == null && DeferredLoad.Realize(UnoObject, text) is { } realized)
        {
            found = realized;
            if (Ccw.Calls) Ccw.Log($"FindName {text}: realized (x:Load)");
        }
        /* a compiled page's content is read by XamlReader into a name scope of its own (XbfLoader), set as the root's
         * content: on Windows LoadComponent's names are the root's, so the root finds them */
        if (found == null && UnoObject is Microsoft.UI.Xaml.Controls.ContentControl { Content: Microsoft.UI.Xaml.FrameworkElement content })
            found = content.FindName(text);
        else if (found == null && UnoObject is Microsoft.UI.Xaml.Controls.UserControl { Content: Microsoft.UI.Xaml.FrameworkElement userContent })
            found = userContent.FindName(text);
        if (Ccw.Calls) Ccw.Log($"FindName {text} in {(UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name}: {found?.GetType().Name ?? "not found"}");
        if (found is Microsoft.UI.Xaml.UIElement element && UI_Xaml_Markup_XamlMarkupHelper_Factory.Unloaded.TryGetValue(element, out var visibility))
        {
            UI_Xaml_Markup_XamlMarkupHelper_Factory.Unloaded.Remove(element);
            element.Visibility = (Microsoft.UI.Xaml.Visibility)visibility;
            /* on Windows this is a new element, enabled: the old one was disabled by its binding as the mode was left
             * (the Calculator's keypad: IsEnabled and x:Load are both bound to IsStandard) */
            (element as Microsoft.UI.Xaml.Controls.Control)?.ClearValue(Microsoft.UI.Xaml.Controls.Control.IsEnabledProperty);
            if (Ccw.Calls) Ccw.Log($"FindName: {element.GetType().Name} {(element as Microsoft.UI.Xaml.FrameworkElement)?.Name} loaded again, visibility {visibility}");
        }
        *result = Boxing.Box(found);
        return 0;
    }
}

/* the application's Visibility changes, by element (lab trace) */
public unsafe partial class UI_Xaml_UIElement
{
    int IUI_Xaml_IUIElement_Abi.put_Visibility(int value)
    {
        if (Ccw.Calls) Ccw.Log($"put_Visibility {UnoObject?.GetType().Name} {(UnoObject as Microsoft.UI.Xaml.FrameworkElement)?.Name} = {value}");
        Reflect.Set(this, "Visibility", (long)value);
        return 0;
    }
}
