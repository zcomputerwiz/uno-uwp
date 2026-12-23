// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
/* The structures of Windows.UI.Xaml as values of dependency properties: an IReference<Thickness> and the like, which
 * PropertyValue cannot make (GetValue and SetValue of Padding, CornerRadius, ...; BXAML-85). The bytes are those of the
 * structure in the Windows metadata. Each has a class name as Windows gives it, by which C#/WinRT finds the type. */
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

sealed unsafe class StructReference : ShimObject
{
    sealed record Kind(string Name, Guid Iid, int Size, Func<object, byte[]> Write, Func<byte[], object> Read);

    static byte[] Doubles(params double[] v) => MemoryMarshal.AsBytes<double>(v).ToArray();
    static double At(byte[] b, int i) => BitConverter.ToDouble(b, 8 * i);
    static byte[] Join(byte[] a, int b) => [.. a, .. BitConverter.GetBytes(b), 0, 0, 0, 0];

    static Kind Make(string name, string fields, int size, Func<object, byte[]> write, Func<byte[], object> read) =>
        new(name, PInterface.Iid($"pinterface({{61c17706-2d65-11e0-9ae8-d48564015472}};struct({name};{fields}))"), size, write, read);

    static readonly Dictionary<Type, Kind> kinds = new()
    {
        [typeof(Mux.Thickness)] = Make("Windows.UI.Xaml.Thickness", "f8;f8;f8;f8", 32,
            o => { var t = (Mux.Thickness)o; return Doubles(t.Left, t.Top, t.Right, t.Bottom); },
            b => new Mux.Thickness(At(b, 0), At(b, 1), At(b, 2), At(b, 3))),
        [typeof(Mux.CornerRadius)] = Make("Windows.UI.Xaml.CornerRadius", "f8;f8;f8;f8", 32,
            o => { var c = (Mux.CornerRadius)o; return Doubles(c.TopLeft, c.TopRight, c.BottomRight, c.BottomLeft); },
            b => new Mux.CornerRadius(At(b, 0), At(b, 1), At(b, 2), At(b, 3))),
        [typeof(Mux.GridLength)] = Make("Windows.UI.Xaml.GridLength", "f8;enum(Windows.UI.Xaml.GridUnitType;i4)", 16,
            o => { var g = (Mux.GridLength)o; return Join(Doubles(g.Value), (int)g.GridUnitType); },
            b => new Mux.GridLength(At(b, 0), (Mux.GridUnitType)BitConverter.ToInt32(b, 8))),
        [typeof(Mux.Duration)] = Make("Windows.UI.Xaml.Duration", "struct(Windows.Foundation.TimeSpan;i8);enum(Windows.UI.Xaml.DurationType;i4)", 16,
            o => { var d = (Mux.Duration)o; return Join(BitConverter.GetBytes(d.HasTimeSpan ? d.TimeSpan.Ticks : 0L), d.HasTimeSpan ? 1 : d == Mux.Duration.Forever ? 2 : 0); },
            b => BitConverter.ToInt32(b, 8) switch { 1 => new Mux.Duration(TimeSpan.FromTicks(BitConverter.ToInt64(b, 0))), 2 => Mux.Duration.Forever, _ => Mux.Duration.Automatic }),
        [typeof(Windows.UI.Color)] = Make("Windows.UI.Color", "u1;u1;u1;u1", 4,
            o => { var c = (Windows.UI.Color)o; return [c.A, c.R, c.G, c.B]; },
            b => Windows.UI.Color.FromArgb(b[0], b[1], b[2], b[3])),
        [typeof(Windows.UI.Text.FontWeight)] = Make("Windows.UI.Text.FontWeight", "u2", 2,
            o => BitConverter.GetBytes(((Windows.UI.Text.FontWeight)o).Weight),
            b => new Windows.UI.Text.FontWeight(BitConverter.ToUInt16(b, 0))),
    };

    static readonly IntPtr vtbl = MakeVtbl();

    readonly Kind kind;
    readonly byte[] bytes;

    StructReference(Kind kind, byte[] bytes)
    {
        this.kind = kind;
        this.bytes = bytes;
    }

    public override string RuntimeClassName => $"Windows.Foundation.IReference`1<{kind.Name}>";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => [(kind.Iid, vtbl, _ => true)];

    /* an AddRef'd IReference<T>, or zero for another type */
    public static IntPtr Box(object value) =>
        kinds.TryGetValue(value.GetType(), out var kind) ? Ccw.Get(new StructReference(kind, kind.Write(value)), kind.Iid) : IntPtr.Zero;

    /* the structure in an IReference<T> for a property of that type (or of its Nullable), else null */
    public static object? Read(IntPtr p, Type target)
    {
        if (!kinds.TryGetValue(Nullable.GetUnderlyingType(target) ?? target, out var kind) || Ccw.QueryInterface(p, kind.Iid, out var reference) < 0) return null;
        var bytes = new byte[kind.Size];
        int hr;
        fixed (byte* b = bytes) hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(IntPtr**)reference)[6])(reference, b);
        Ccw.ComRelease(reference);
        Marshal.ThrowExceptionForHR(hr);
        return kind.Read(bytes);
    }

    static IntPtr MakeVtbl()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(StructReference), sizeof(IntPtr) * 7);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&GetValue;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetValue(IntPtr b, byte* result)
    {
        if (result == null) return unchecked((int)0x80004003);   /* E_POINTER */
        var bytes = ((StructReference)Ccw.Target(b)).bytes;
        for (int i = 0; i < bytes.Length; i++) result[i] = bytes[i];
        return 0;
    }
}
