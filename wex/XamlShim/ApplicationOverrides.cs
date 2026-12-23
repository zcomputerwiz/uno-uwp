// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The base implementations that an application's overrides call (base.OnLaunched(args)): they do nothing on Windows. Uno's are not
// reachable by name, and the generated ones refused with E_NOTIMPL, which ended the Microsoft Store.
namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Application
{
    int IUI_Xaml_IApplicationOverrides_Abi.OnActivated(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides_Abi.OnLaunched(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides_Abi.OnFileActivated(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides_Abi.OnSearchActivated(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides_Abi.OnShareTargetActivated(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides_Abi.OnFileOpenPickerActivated(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides_Abi.OnFileSavePickerActivated(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides_Abi.OnCachedFileUpdaterActivated(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides_Abi.OnWindowCreated(IntPtr @args) => 0;
    int IUI_Xaml_IApplicationOverrides2_Abi.OnBackgroundActivated(IntPtr @args) => 0;
}
