// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// ResourceDictionary across the ABI: its generated interfaces plus IMap<Object, Object> (Lookup, Size, HasKey, Insert,
// Remove, Clear) over the Uno dictionary. Lookup and HasKey search merged and theme dictionaries too, as Uno's
// dictionary does (and Windows' Lookup); Size counts the dictionary's own entries.
//
// A time written in XAML comes out as Windows keeps it (probe res1, Windows 11): <Duration>0:0:0.3</Duration> and a KeyTime
// are a Double, the seconds, and Automatic and Forever a String. Only one that code put in is a Duration again. Media Player
// casts such a resource to a number when it makes its now-playing picture, and made none.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

public sealed unsafe partial class UI_Xaml_ResourceDictionary
{
    const string IMap = "{3c2925fe-8519-45c1-aa79-197b6718c1c1}", IIterable = "{faa585ea-6214-4217-afda-7f46de5869b3}",
                 IKeyValuePair = "{02b51929-c1c4-4a7e-8940-0312b5c18500}", Object = "cinterface(IInspectable)";

    /* after the vtables: static fields are initialized in the order written */
    static readonly IntPtr MapVtbl = MakeMap();
    static readonly IntPtr IterableVtbl = MakeIterable();

    static readonly (Guid, IntPtr, Func<object, bool>)[] table =
        [(PInterface.Iid($"pinterface({IMap};{Object};{Object})"), MapVtbl, _ => true),
         (PInterface.Iid($"pinterface({IIterable};pinterface({IKeyValuePair};{Object};{Object}))"), IterableVtbl, _ => true)];

    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    /* the property's type is IMap<Object, Object>, not the class: the application calls the map's methods on it */
    int IUI_Xaml_IResourceDictionary_Abi.get_ThemeDictionaries(IntPtr* result)
    {
        var themes = ((Mux.ResourceDictionary)UnoObject!).ThemeDictionaries;
        *result = Ccw.Get(Shim.For(themes), table[0].Item1);
        return 0;
    }

    /* the boxed times that the application put in itself, by the box the dictionary keeps */
    static readonly ConditionalWeakTable<object, object> fromCode = new();

    /* a value of the dictionary as Windows gives it to the application */
    internal static object? AsKept(object? value)
    {
        if (value == null || fromCode.TryGetValue(value, out _)) return value;
        return value switch
        {
            Mux.Duration { HasTimeSpan: true } d => d.TimeSpan.TotalSeconds,
            Mux.Duration d => d == Mux.Duration.Forever ? "Forever" : "Automatic",
            Mux.Media.Animation.KeyTime k => k.TimeSpan.TotalSeconds,
            Mux.Media.Animation.RepeatBehavior r when r == Mux.Media.Animation.RepeatBehavior.Forever => "Forever",
            _ => value,
        };
    }

    static Mux.ResourceDictionary Dict(IntPtr block) => (Mux.ResourceDictionary)((ShimObject)Ccw.Target(block)).UnoObject!;

    static int Run(string what, Func<int> body)
    {
        if (Ccw.Calls) Ccw.Log("call ResourceDictionary " + what);
        try { return body(); }
        catch (Exception e) { return Ccw.Fail(what, e); }
    }

    // ---- IMap<K,V>: Lookup, get_Size, HasKey, GetView, Insert, Remove, Clear ----

    static IntPtr MakeMap()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Xaml_ResourceDictionary), sizeof(IntPtr) * 13);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)&Lookup;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetSize;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, byte*, int>)&HasKey;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetView;
        v[10] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, byte*, int>)&Insert;
        v[11] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)&Remove;
        v[12] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Clear;
        return (IntPtr)v;
    }

    static IntPtr MakeIterable()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Xaml_ResourceDictionary), sizeof(IntPtr) * 7);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&First;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Lookup(IntPtr b, IntPtr key, IntPtr* value) => Run("IMap.Lookup", () =>
    {
        *value = IntPtr.Zero;
        var k = Boxing.Unbox(key);
        if (k == null || !Dict(b).TryGetValue(k, out var v))
        {
            Ccw.Log($"ResourceDictionary.Lookup {k}: not found");
            return unchecked((int)0x8000000B);   /* E_BOUNDS */
        }
        v = AsKept(v);
        *value = Boxing.BoxObject(v);
        if (Ccw.Calls) Ccw.Log($"ResourceDictionary.Lookup {k}: {v?.GetType().FullName}");
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetSize(IntPtr b, uint* size) => Run("IMap.get_Size", () => { *size = (uint)Dict(b).Count; return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int HasKey(IntPtr b, IntPtr key, byte* found) => Run("IMap.HasKey", () =>
    {
        var k = Boxing.Unbox(key);
        *found = (byte)(k != null && Dict(b).TryGetValue(k, out _) ? 1 : 0);
        if (Ccw.Calls) Ccw.Log($"ResourceDictionary.HasKey {k}: {*found}");
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetView(IntPtr b, IntPtr* view) { Ccw.NotImplemented("IMap.GetView"); *view = IntPtr.Zero; return unchecked((int)0x80004001); }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Insert(IntPtr b, IntPtr key, IntPtr value, byte* replaced) => Run("IMap.Insert", () =>
    {
        var d = Dict(b);
        var k = Boxing.Unbox(key) ?? throw new ArgumentNullException(nameof(key));
        *replaced = (byte)(d.ContainsKey(k) ? 1 : 0);
        var v = Boxing.UnboxObject(value);
        if (v is Mux.Duration or Mux.Media.Animation.KeyTime or Mux.Media.Animation.RepeatBehavior) fromCode.AddOrUpdate(v, v);
        d[k] = v;
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Remove(IntPtr b, IntPtr key) => Run("IMap.Remove", () =>
    {
        var k = Boxing.Unbox(key);
        return k != null && Dict(b).Remove(k) ? 0 : unchecked((int)0x8000000B);
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Clear(IntPtr b) => Run("IMap.Clear", () => { Dict(b).Clear(); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int First(IntPtr b, IntPtr* iterator) => Run("IIterable.First", () =>
    {
        /* the entries as they are now: an application may change the dictionary while it goes through them */
        *iterator = Ccw.GetDefault(new DictionaryIterator(Dict(b).Select(e => new DictionaryEntryShim(e.Key, e.Value)).ToList()));
        return 0;
    });

    internal static readonly string PairSig = $"pinterface({IKeyValuePair};{Object};{Object})";
}

/* IKeyValuePair<Object, Object>: one entry of a resource dictionary */
sealed unsafe class DictionaryEntryShim(object key, object? value) : ShimObject
{
    readonly object key = key;
    readonly object? value = value;

    static readonly (Guid, IntPtr, Func<object, bool>)[] table = [(PInterface.Iid(UI_Xaml_ResourceDictionary.PairSig), Make(), _ => true)];

    public override string RuntimeClassName => "Windows.Foundation.Collections.IKeyValuePair`2<Object, Object>";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static IntPtr Make()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(DictionaryEntryShim), sizeof(IntPtr) * 8);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetKey;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetValue;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetKey(IntPtr b, IntPtr* result) => Get("IKeyValuePair.get_Key", ((DictionaryEntryShim)Ccw.Target(b)).key, result);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetValue(IntPtr b, IntPtr* result) => Get("IKeyValuePair.get_Value", UI_Xaml_ResourceDictionary.AsKept(((DictionaryEntryShim)Ccw.Target(b)).value), result);

    static int Get(string what, object? o, IntPtr* result)
    {
        *result = IntPtr.Zero;
        /* the key of an implicit style is its Type: on Windows its name */
        try { *result = Boxing.BoxObject(o is Type t ? t.FullName!.Replace("Microsoft.UI.Xaml.", "Windows.UI.Xaml.") : o); return 0; }
        catch (Exception e) { return Ccw.Fail(what, e); }
    }
}

/* IIterator<IKeyValuePair<Object, Object>> */
sealed unsafe class DictionaryIterator(List<DictionaryEntryShim> entries) : ShimObject
{
    readonly List<DictionaryEntryShim> entries = entries;
    int index;

    static readonly (Guid, IntPtr, Func<object, bool>)[] table =
        [(PInterface.Iid($"pinterface({{6a79e863-4300-459a-9966-cbb660963ee1}};{UI_Xaml_ResourceDictionary.PairSig})"), Make(), _ => true)];

    public override string RuntimeClassName => "Windows.Foundation.Collections.IIterator`1<Windows.Foundation.Collections.IKeyValuePair`2<Object, Object>>";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => table;

    static IntPtr Make()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(DictionaryIterator), sizeof(IntPtr) * 10);
        Ccw.FillInspectable(v);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetCurrent;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&GetHasCurrent;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&MoveNext;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, uint*, int>)&GetMany;
        return (IntPtr)v;
    }

    static DictionaryIterator Self(IntPtr b) => (DictionaryIterator)Ccw.Target(b);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCurrent(IntPtr b, IntPtr* item)
    {
        var s = Self(b);
        *item = IntPtr.Zero;
        if (s.index >= s.entries.Count) return unchecked((int)0x8000000B);   /* E_BOUNDS */
        *item = Ccw.GetDefault(s.entries[s.index]);
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetHasCurrent(IntPtr b, byte* has) { var s = Self(b); *has = (byte)(s.index < s.entries.Count ? 1 : 0); return 0; }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int MoveNext(IntPtr b, byte* has)
    {
        var s = Self(b);
        if (s.index < s.entries.Count) s.index++;
        *has = (byte)(s.index < s.entries.Count ? 1 : 0);
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMany(IntPtr b, uint capacity, IntPtr* items, uint* actual)
    {
        var s = Self(b);
        uint n = 0;
        while (s.index < s.entries.Count && n < capacity) items[n++] = Ccw.GetDefault(s.entries[s.index++]);
        *actual = n;
        return 0;
    }
}
