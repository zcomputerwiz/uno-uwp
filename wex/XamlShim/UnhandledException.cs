// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* Application.UnhandledException's arguments. The event itself is that of Uno's running Application (Events.Add); Windows
 * gives the error as an HRESULT, Uno as the exception. */
namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_UnhandledExceptionEventArgs
{
    int IUI_Xaml_IUnhandledExceptionEventArgs_Abi.get_Exception(int* result)
    {
        var exception = (UnoObject as Microsoft.UI.Xaml.UnhandledExceptionEventArgs)?.Exception;
        if (exception != null) Ccw.Log($"unhandled exception: {(Ccw.Calls ? exception.ToString() : exception.GetType().Name + " " + exception.Message)}");
        *result = exception?.HResult ?? unchecked((int)0x80004005);
        return 0;
    }
}
