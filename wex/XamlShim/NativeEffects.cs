// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Compositor.CreateEffectFactory: an application describes an effect (a blur, a tint, a blend of two brushes) with Win2D's effect objects or with its own.
// The description tells about itself through IGraphicsEffectD2D1Interop: which Direct2D effect it is, its values, its sources. Uno draws such
// descriptions; the one here reads the application's, once, as Windows does when the factory is made. What Uno does not know is accepted and not
// drawn, as before (CompositionOwn.cs).
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Graphics.Effects;
using Windows.Graphics.Effects.Interop;
using Muc = Microsoft.UI.Composition;

namespace XamlShim.Abi;

sealed unsafe class NativeEffect : IGraphicsEffect, IGraphicsEffectSource, IGraphicsEffectD2D1Interop
{
    static readonly Guid IID_Interop = new("2fc57384-a068-44d7-a331-30982fcf7177");
    static readonly Guid IID_IGraphicsEffect = new("cb51c0ce-8fe6-4636-b202-861faa07d8f3");
    static readonly Guid IID_ICompositionEffectSourceParameter = new("858ab13a-3292-4e4e-b3bb-2b6c6544a6ee");
    const uint Absent = 0xff;

    readonly IntPtr native;
    readonly Guid id;
    readonly object?[] values;
    readonly IGraphicsEffectSource?[] sources;
    readonly Dictionary<string, (uint Index, GraphicsEffectPropertyMapping Mapping)> names = [];
    readonly GraphicsEffectPropertyMapping[] mappings;

    IntPtr* Vtbl => *(IntPtr**)native;

    /* takes the reference on interop */
    NativeEffect(IntPtr interop)
    {
        native = interop;
        Guid found;
        uint count;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)Vtbl[3])(native, &found));
        id = found;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl[5])(native, &count));
        values = new object?[count];
        mappings = new GraphicsEffectPropertyMapping[count];
        for (var i = 0u; i < count; i++)
        {
            IntPtr value;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl[6])(native, i, &value));
            values[i] = Read(value);
        }
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl[8])(native, &count));
        sources = new IGraphicsEffectSource?[count];
        for (var i = 0u; i < count; i++)
        {
            IntPtr source;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl[7])(native, i, &source) < 0 || source == IntPtr.Zero) continue;
            sources[i] = Source(source);
            Ccw.ComRelease(source);
        }
        /* by its name the application finds the effect again, to change a value of it (EffectValues.cs) */
        if (Ccw.QueryInterface(native, IID_IGraphicsEffect, out var named) < 0) return;
        IntPtr h = IntPtr.Zero;
        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)named)[6])(named, &h) >= 0) { Name = HString.Read(h); HString.Delete(h); }
        Ccw.ComRelease(named);
    }

    NativeEffect(NativeEffect other)
    {
        Ccw.ComAddRef(native = other.native);
        (id, Name) = (other.id, other.Name);
        values = (object?[])other.values.Clone();
        mappings = (GraphicsEffectPropertyMapping[])other.mappings.Clone();
        names = new(other.names);
        sources = [.. other.sources.Select(s => s is NativeEffect effect ? new NativeEffect(effect) : s)];
    }

    /* the same effects with values of their own */
    internal NativeEffect Copy() => new(this);

    /* this effect or the one of its sources that has the name */
    internal NativeEffect? Named(string name) => Name == name ? this : sources.OfType<NativeEffect>().Select(s => s.Named(name)).FirstOrDefault(s => s != null);

    internal uint? IndexOf(string property)
    {
        GetNamedPropertyMapping(property, out var index, out _);
        return index == Absent ? null : index;
    }

    /* a value in the application's units, kept as the description gives it; false when it is the same */
    internal bool Set(uint index, object value)
    {
        object? given = value switch
        {
            float f when mappings[index] == GraphicsEffectPropertyMapping.RadiansToDegrees => f * 180 / MathF.PI,
            float f => f,
            Windows.UI.Color c when mappings[index] == GraphicsEffectPropertyMapping.ColorToVector3 => new[] { c.R / 255f, c.G / 255f, c.B / 255f },
            Windows.UI.Color c => new[] { c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f },
            Vector2 v => new[] { v.X, v.Y },
            Vector3 v => new[] { v.X, v.Y, v.Z },
            _ => null,
        };
        var now = values[index];
        if (given == null || now != null && given.GetType() != now.GetType() || (given is float[] a && now is float[] b ? a.AsSpan().SequenceEqual(b) : Equals(given, now))) return false;
        values[index] = given;
        return true;
    }

    ~NativeEffect() => Ccw.ComRelease(native);

    /* the description behind an IGraphicsEffect of the application's, or null */
    internal static NativeEffect? Of(IntPtr effect) => Ccw.QueryInterface(effect, IID_Interop, out var interop) < 0 ? null : new NativeEffect(interop);

    /* a place that a brush will fill, by its name, or another effect */
    static IGraphicsEffectSource? Source(IntPtr source)
    {
        if (Ccw.QueryInterface(source, IID_ICompositionEffectSourceParameter, out var place) < 0) return Of(source);
        IntPtr h = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)place)[6])(place, &h);
        Ccw.ComRelease(place);
        Marshal.ThrowExceptionForHR(hr);
        var name = HString.Read(h);
        HString.Delete(h);
        return new Muc.CompositionEffectSourceParameter(name);
    }

    /* an IPropertyValue: a number, a truth value, or an array of floats (a vector, a colour, a matrix) */
    static object? Read(IntPtr value)
    {
        if (value == IntPtr.Zero) return null;
        try
        {
            int type;
            var v = *(IntPtr**)value;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)v[6])(value, &type));
            if (type != 1032) return Boxing.Unbox(value);        /* PropertyType.SingleArray */
            uint length;
            float* numbers;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, uint*, float**, int>)v[33])(value, &length, &numbers));
            var all = new Span<float>(numbers, (int)length).ToArray();
            Marshal.FreeCoTaskMem((IntPtr)numbers);
            return all;
        }
        finally { Ccw.ComRelease(value); }
    }

    public string Name { get; set; } = "";

    public Guid GetEffectId() => id;
    public uint GetPropertyCount() => (uint)values.Length;
    public uint GetSourceCount() => (uint)sources.Length;
    public IGraphicsEffectSource? GetSource(uint index) => index < sources.Length ? sources[index] : null;

    /* The values are Direct2D's already (an angle in degrees), so that an angle needs no conversion any more. A name the effect does not have: 0xFF. */
    public void GetNamedPropertyMapping(string name, out uint index, out GraphicsEffectPropertyMapping mapping)
    {
        if (!names.TryGetValue(name, out var known))
        {
            uint at = Absent;
            int kind = 0;
            int hr;
            fixed (char* n = name) hr = ((delegate* unmanaged[Stdcall]<IntPtr, char*, uint*, int*, int>)Vtbl[4])(native, n, &at, &kind);
            known = hr < 0 || at >= values.Length ? (Absent, GraphicsEffectPropertyMapping.Unknown) : (at, (GraphicsEffectPropertyMapping)kind);
            names[name] = known;
            if (known.Index != Absent) mappings[known.Index] = known.Mapping;
        }
        index = known.Index;
        mapping = known.Mapping == GraphicsEffectPropertyMapping.RadiansToDegrees ? GraphicsEffectPropertyMapping.Direct : known.Mapping;
    }

    /* in the types that Uno's drawing of the effects takes */
    public object? GetProperty(uint index)
    {
        if (index >= values.Length) return null;
        if (values[index] is not float[] all) return values[index];
        static byte Part(float x) => (byte)Math.Clamp(MathF.Round(x * 255), 0, 255);
        return mappings[index] switch
        {
            GraphicsEffectPropertyMapping.ColorToVector4 when all.Length == 4 => Windows.UI.Color.FromArgb(Part(all[3]), Part(all[0]), Part(all[1]), Part(all[2])),
            GraphicsEffectPropertyMapping.ColorToVector3 when all.Length == 3 => Windows.UI.Color.FromArgb(255, Part(all[0]), Part(all[1]), Part(all[2])),
            _ => all.Length switch
            {
                2 => new Vector2(all[0], all[1]),
                3 => new Vector3(all[0], all[1], all[2]),
                6 => new Matrix3x2(all[0], all[1], all[2], all[3], all[4], all[5]),
                _ => all,
            },
        };
    }
}
