// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Navigation: Uno's Frame does it (history, page cache, back and forward, events). The application names its pages by TypeName;
// Uno makes a page from a .NET type, so it gets the page's stand-in type (NativeControls), whose constructor makes the
// application's page through its IXamlMetadataProvider. The stand-in calls the page's navigation overrides (IPageOverrides).
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;
using MuxNavigation = Microsoft.UI.Xaml.Navigation;
using UnoControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

public static unsafe class PageNavigation
{
    static readonly MethodInfo callOverride = typeof(PageNavigation).GetMethod(nameof(CallOverride))!;
    static readonly string[] overrides = ["OnNavigatedTo", "OnNavigatedFrom", "OnNavigatingFrom"];
    [ThreadStatic] static bool navigating;

    static PageNavigation()
    {
        /* Uno keeps a page as its assembly-qualified name and asks the runtime for the type again */
        var standIns = NativeControls.StandInAssembly;
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) => new AssemblyName(e.Name).Name == standIns.GetName().Name ? standIns : null;
    }

    /* makes the static constructor run */
    internal static void Start() { }

    internal static void DefineOverrides(TypeBuilder builder, Type unoBase)
    {
        foreach (var name in overrides)
        {
            var uno = unoBase.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
            var method = builder.DefineMethod(name, MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.HideBySig, typeof(void),
                                              [uno.GetParameters()[0].ParameterType]);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, name);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, callOverride);
            il.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(method, uno);
        }
    }

    /* the application's override NAME for the page SELF; its failure fails the navigation, as on Windows */
    public static void CallOverride(object self, string name, object args)
    {
        var native = NativeControls.NativeOf(self);
        if (native == IntPtr.Zero || Ccw.QueryInterface(native, Iids.UI_Xaml_Controls_IPageOverrides, out var page) < 0) return;
        IntPtr abi = IntPtr.Zero;
        try
        {
            abi = Boxing.Box(args);
            int hr = name switch
            {
                "OnNavigatedTo" => UI_Xaml_Controls_IPageOverrides_Call.OnNavigatedTo(page, abi),
                "OnNavigatedFrom" => UI_Xaml_Controls_IPageOverrides_Call.OnNavigatedFrom(page, abi),
                _ => UI_Xaml_Controls_IPageOverrides_Call.OnNavigatingFrom(page, abi),
            };
            Ccw.Log($"{name} {self.GetType().FullName}: {hr:x8}");
            Marshal.ThrowExceptionForHR(hr);
        }
        finally
        {
            if (abi != IntPtr.Zero) Ccw.ComRelease(abi);
            Ccw.ComRelease(page);
        }
    }

    /* the application's constructor of a stand-in failed: a page that is navigated to does not exist then */
    internal static void Failed(object self, int hr)
    {
        if (navigating && self is UnoControls.Page) Marshal.ThrowExceptionForHR(hr);
    }

    internal static int Navigate(UnoControls.Frame frame, TypeName type, IntPtr parameter, Func<Type, object?, bool> navigate, byte* result)
    {
        *result = 0;
        var name = HString.Read(type.Name);
        var page = NativeTypes.For(type);
        Ccw.Log($"Navigate {name}: {page.FullName}");
        if (!typeof(UnoControls.Page).IsAssignableFrom(page))
        {
            Ccw.Log($"Navigate {name}: not a page of the application's metadata");
            return unchecked((int)0x80004005);
        }
        var before = navigating;
        navigating = true;
        try { *result = (byte)(navigate(page, Boxing.UnboxObject(parameter)) ? 1 : 0); }
        finally { navigating = before; }
        return 0;
    }

    internal static int PageType(Type? t, TypeName* result)
    {
        /* no page: an empty name of the kind Custom, never "Object" */
        *result = t == null ? new TypeName { Name = IntPtr.Zero, Kind = 2 } : NativeObjects.ToTypeName(t);
        return 0;
    }
}

public unsafe partial class UI_Xaml_Controls_Frame
{
    UnoControls.Frame Uno => (UnoControls.Frame)UnoObject!;

    int IUI_Xaml_Controls_IFrame_Abi.Navigate(TypeName type, IntPtr parameter, byte* result) =>
        PageNavigation.Navigate(Uno, type, parameter, (t, p) => Uno.Navigate(t, p), result);

    int IUI_Xaml_Controls_IFrame2_Abi.Navigate(TypeName type, IntPtr parameter, IntPtr infoOverride, byte* result)
    {
        var info = Boxing.Unbox(infoOverride) as Mux.Media.Animation.NavigationTransitionInfo;
        return PageNavigation.Navigate(Uno, type, parameter, (t, p) => Uno.Navigate(t, p, info), result);
    }

    int IUI_Xaml_Controls_IFrame5_Abi.NavigateToType(TypeName type, IntPtr parameter, IntPtr navigationOptions, byte* result)
    {
        var options = Boxing.Unbox(navigationOptions) as MuxNavigation.FrameNavigationOptions;
        return PageNavigation.Navigate(Uno, type, parameter, (t, p) => Uno.NavigateToType(t, p, options), result);
    }

    int IUI_Xaml_Controls_IFrame_Abi.get_CurrentSourcePageType(TypeName* result) => PageNavigation.PageType(Uno.CurrentSourcePageType, result);
    int IUI_Xaml_Controls_IFrame_Abi.get_SourcePageType(TypeName* result) => PageNavigation.PageType(Uno.SourcePageType, result);
    int IUI_Xaml_Controls_IFrame_Abi.put_SourcePageType(TypeName value)
    {
        byte done;
        return PageNavigation.Navigate(Uno, value, IntPtr.Zero, (t, _) => { Uno.SourcePageType = t; return true; }, &done);
    }
}

public unsafe partial class UI_Xaml_Navigation_NavigationEventArgs
{
    int IUI_Xaml_Navigation_INavigationEventArgs_Abi.get_SourcePageType(TypeName* result) =>
        PageNavigation.PageType(((MuxNavigation.NavigationEventArgs)UnoObject!).SourcePageType, result);
}

public unsafe partial class UI_Xaml_Navigation_NavigatingCancelEventArgs
{
    int IUI_Xaml_Navigation_INavigatingCancelEventArgs_Abi.get_SourcePageType(TypeName* result) =>
        PageNavigation.PageType(((MuxNavigation.NavigatingCancelEventArgs)UnoObject!).SourcePageType, result);
}

public unsafe partial class UI_Xaml_Navigation_NavigationFailedEventArgs
{
    int IUI_Xaml_Navigation_INavigationFailedEventArgs_Abi.get_SourcePageType(TypeName* result) =>
        PageNavigation.PageType(((MuxNavigation.NavigationFailedEventArgs)UnoObject!).SourcePageType, result);
    int IUI_Xaml_Navigation_INavigationFailedEventArgs_Abi.get_Exception(int* result)
    {
        *result = ((MuxNavigation.NavigationFailedEventArgs)UnoObject!).Exception?.HResult ?? unchecked((int)0x80004005);
        return 0;
    }
}

public unsafe partial class UI_Xaml_Navigation_PageStackEntry
{
    int IUI_Xaml_Navigation_IPageStackEntry_Abi.get_SourcePageType(TypeName* result) =>
        PageNavigation.PageType(((MuxNavigation.PageStackEntry)UnoObject!).SourcePageType, result);
}

public unsafe partial class UI_Xaml_Navigation_PageStackEntry_Factory
{
    int IUI_Xaml_Navigation_IPageStackEntryFactory_Abi.CreateInstance(TypeName type, IntPtr parameter, IntPtr info, IntPtr* result)
    {
        var entry = new MuxNavigation.PageStackEntry(NativeTypes.For(type), Boxing.UnboxObject(parameter),
                                                     Boxing.Unbox(info) as Mux.Media.Animation.NavigationTransitionInfo);
        *result = Boxing.Box(entry);
        return 0;
    }
}
