// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The overrides of an application's control that tell it about a change: IContentControlOverrides (OnContentChanged: Media Player's time displays are
// content controls, whose content the transport controls set), IRangeBaseOverrides (OnValueChanged of its own slider) and IToggleButtonOverrides; and
// IXamlCompositionBrushBaseOverrides, for a brush of its own. The
// stand-in overrides Uno's method, asks the application first, and runs Uno's when the application calls its base.
//
// That call comes back through the same method, with the same arguments. A change that the application makes inside its override comes back there too,
// with others, and the application hears of it again, as on Windows.
//
// Not here yet: IItemsControlOverrides, whose methods answer something (the container of an item).
using System.Reflection;
using System.Reflection.Emit;
using MuxControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

public static unsafe class NativeOverrides
{
    sealed record Group(Type UnoType, Guid Interface, Type Calls, string[] Names);

    static readonly Group[] groups =
    [
        new(typeof(MuxControls.ContentControl), Iids.UI_Xaml_Controls_IContentControlOverrides, typeof(UI_Xaml_Controls_IContentControlOverrides_Call),
            ["OnContentChanged", "OnContentTemplateChanged", "OnContentTemplateSelectorChanged"]),
        new(typeof(MuxControls.Primitives.RangeBase), Iids.UI_Xaml_Controls_Primitives_IRangeBaseOverrides, typeof(UI_Xaml_Controls_Primitives_IRangeBaseOverrides_Call),
            ["OnMinimumChanged", "OnMaximumChanged", "OnValueChanged"]),
        new(typeof(MuxControls.Primitives.ToggleButton), Iids.UI_Xaml_Controls_Primitives_IToggleButtonOverrides, typeof(UI_Xaml_Controls_Primitives_IToggleButtonOverrides_Call),
            ["OnToggle"]),
        /* a brush of the application's makes its composition brush when it is first used */
        new(typeof(Microsoft.UI.Xaml.Media.XamlCompositionBrushBase), Iids.UI_Xaml_Media_IXamlCompositionBrushBaseOverrides, typeof(UI_Xaml_Media_IXamlCompositionBrushBaseOverrides_Call),
            ["OnConnected", "OnDisconnected"]),
    ];

    /* the application's overrides that run now, innermost last */
    [ThreadStatic] static List<(object Element, string Name, object?[] Arguments)>? running;
    /* the self-test's "application" is made of our own blocks */
    internal static bool TakeOwnBlocks;

    static readonly MethodInfo call = typeof(NativeOverrides).GetMethod(nameof(Call))!;

    /* the application's override NAME for a stand-in; false when Uno's is to run: the application has none, or this is its call to the base */
    public static bool Call(object self, string name, object?[] arguments)
    {
        var stack = running ??= [];
        var depth = 0;
        for (var i = stack.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(stack[i].Element, self) || stack[i].Name != name) continue;
            if (depth++ == 0 && stack[i].Arguments.SequenceEqual(arguments)) return false;
            if (depth > 20) { Ccw.Log($"{name} of {self.GetType().FullName}: changes itself without end"); return false; }
        }
        var native = NativeControls.Native(self);
        if (native == IntPtr.Zero) return false;
        var group = groups.First(g => Array.IndexOf(g.Names, name) >= 0);
        if (NativeControls.HasNone(self, group.Interface)) return false;
        if (Ccw.QueryInterface(native, group.Interface, out var overrides) < 0) return false;
        if (!TakeOwnBlocks && Ccw.IsOwnBlock(overrides))
        {
            Ccw.ComRelease(overrides);
            if (NativeControls.SetNone(self, group.Interface) && Ccw.Tracing) Ccw.Log($"override {name}: {self.GetType().FullName} has none of its kind");
            return false;
        }
        var method = group.Calls.GetMethod(name)!;
        var takes = method.GetParameters();
        var given = new object?[arguments.Length + 1];
        given[0] = overrides;
        stack.Add((self, name, arguments));
        if (Ccw.Tracing) Ccw.Log($"override {name} of {self.GetType().Name}: {string.Join(", ", arguments.Select(a => a is string or double ? $"{a}" : a?.GetType().Name ?? "null"))}");
        try
        {
            for (var i = 0; i < arguments.Length; i++)
                given[i + 1] = takes[i + 1].ParameterType == typeof(double) ? arguments[i]    /* by the method: a content may be a number, too */
                             : name == "OnContentTemplateChanged" ? Boxing.BoxAs(arguments[i], Iids.UI_Xaml_IDataTemplate)
                             : name == "OnContentTemplateSelectorChanged" ? Boxing.BoxAs(arguments[i], Iids.UI_Xaml_Controls_IDataTemplateSelector)
                             : Boxing.BoxObject(arguments[i]);
            int hr = (int)method.Invoke(null, given)!;
            if (hr < 0) Ccw.Log($"{name} of {self.GetType().FullName}: {hr:x8}");
            return true;
        }
        finally
        {
            stack.RemoveAt(stack.Count - 1);
            for (var i = 1; i < given.Length; i++) if (given[i] is IntPtr p && p != IntPtr.Zero) Ccw.ComRelease(p);
            Ccw.ComRelease(overrides);
        }
    }

    /* the overrides of a stand-in type over unoBase */
    internal static void Define(TypeBuilder builder, Type unoBase)
    {
        foreach (var group in groups)
        {
            if (!group.UnoType.IsAssignableFrom(unoBase)) continue;
            foreach (var name in group.Names)
            {
                var uno = unoBase.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == name && m.IsVirtual && !m.IsFinal && m.ReturnType == typeof(void) && (m.IsFamily || m.IsPublic || m.IsFamilyOrAssembly));
                if (uno == null) { Ccw.Log($"override {name}: Uno's {unoBase.Name} has none"); continue; }
                var parameters = uno.GetParameters().Select(p => p.ParameterType).ToArray();
                var method = builder.DefineMethod(name, (uno.IsPublic ? MethodAttributes.Public : MethodAttributes.Family) | MethodAttributes.Virtual | MethodAttributes.HideBySig,
                                                  typeof(void), parameters);
                var g = method.GetILGenerator();
                var done = g.DefineLabel();
                g.Emit(OpCodes.Ldarg_0);
                g.Emit(OpCodes.Ldstr, name);
                g.Emit(OpCodes.Ldc_I4, parameters.Length);
                g.Emit(OpCodes.Newarr, typeof(object));
                for (var i = 0; i < parameters.Length; i++)
                {
                    g.Emit(OpCodes.Dup);
                    g.Emit(OpCodes.Ldc_I4, i);
                    g.Emit(OpCodes.Ldarg, (short)(i + 1));
                    if (parameters[i].IsValueType) g.Emit(OpCodes.Box, parameters[i]);
                    g.Emit(OpCodes.Stelem_Ref);
                }
                g.Emit(OpCodes.Call, call);
                g.Emit(OpCodes.Brtrue, done);
                g.Emit(OpCodes.Ldarg_0);
                for (var i = 0; i < parameters.Length; i++) g.Emit(OpCodes.Ldarg, (short)(i + 1));
                g.Emit(OpCodes.Call, uno);
                g.MarkLabel(done);
                g.Emit(OpCodes.Ret);
                builder.DefineMethodOverride(method, uno);
            }
        }
    }
}
