// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// An object of the application that a page makes as an element and gives to a Command property (<Button.Command><my:ScrollCommand/>):
// Uno's property takes only .NET's ICommand, so the stand-in of a class that is no element is one, and hands each call to the
// application's Windows.UI.Xaml.Input.ICommand. Which classes are commands is not in the application's metadata, so all of them
// get it; one that is no command can never be executed, and the log says so.

using System.Reflection;
using System.Reflection.Emit;
using System.Windows.Input;

namespace XamlShim.Abi;

public static class NativeCommands
{
    /* the application's command of a stand-in for one call: not kept, because the application's object holds the stand-in */
    static unsafe NativeCommand? Of(object self)
    {
        var native = NativeControls.NativeOf(self);
        if (native != IntPtr.Zero && Ccw.QueryInterface(native, Iids.UI_Xaml_Input_ICommand, out var command) >= 0) return new NativeCommand(command);
        Ccw.Log($"{self.GetType().FullName}: used as a command, {(native == IntPtr.Zero ? "no native object" : "but it is none")}");
        return null;
    }

    public static bool CanExecute(object self, object? parameter)
    {
        using var command = Of(self);
        return command?.CanExecute(parameter) ?? false;
    }

    public static void Execute(object self, object? parameter)
    {
        using var command = Of(self);
        command?.Execute(parameter);
    }

    /* the handlers of a stand-in; the application's event is asked for once, with the first of them */
    sealed class Listeners { public EventHandler? Handlers; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Listeners> listeners = new();

    public static void AddChanged(object self, EventHandler? handler)
    {
        if (handler == null) return;
        if (!listeners.TryGetValue(self, out var l))
        {
            listeners.Add(self, l = new Listeners());
            var weak = new WeakReference<object>(self);
            using var command = Of(self);
            if (command != null) command.CanExecuteChanged += (_, e) => { if (weak.TryGetTarget(out var s)) l.Handlers?.Invoke(s, e); };
        }
        l.Handlers += handler;
    }

    public static void RemoveChanged(object self, EventHandler? handler)
    {
        if (listeners.TryGetValue(self, out var l)) l.Handlers -= handler;
    }

    /* ICommand on the type of a stand-in, under names of its own: the application's class may have members Execute and CanExecute */
    internal static void Define(TypeBuilder builder)
    {
        builder.AddInterfaceImplementation(typeof(ICommand));
        foreach (var (method, helper) in new[] { ("CanExecute", nameof(CanExecute)), ("Execute", nameof(Execute)), ("add_CanExecuteChanged", nameof(AddChanged)),
                                                 ("remove_CanExecuteChanged", nameof(RemoveChanged)) })
        {
            var of = typeof(ICommand).GetMethod(method)!;
            var m = builder.DefineMethod("ICommand." + method, MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig |
                                         MethodAttributes.NewSlot, of.ReturnType, Array.ConvertAll(of.GetParameters(), p => p.ParameterType));
            var il = m.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(NativeCommands).GetMethod(helper)!);
            il.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(m, of);
        }
    }
}
