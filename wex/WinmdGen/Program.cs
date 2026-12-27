// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// WinmdGen: reads a WinRT metadata file (Windows.winmd) and emits C# ABI code for the runtime classes named on the
// command line: for every interface a class implements (its own, its base classes', their required interfaces) and
// for its factory, statics and composable interfaces:
//   * the IID,
//   * an ABI interface (I<Name>_Abi) whose methods take the raw ABI parameters and by default log the call and return
//     E_NOTIMPL, so an implementation overrides only what it needs,
//   * a vtable of [UnmanagedCallersOnly] thunks that dispatch to the managed object behind a CCW (Ccw.Target),
//   * a caller (<Name>_Call) with one static method per vtable slot, for calling native objects.
// Delegates named with --delegate get a caller only (Invoke at slot 3). Structs and enums used in signatures are
// emitted as blittable structs and their underlying integer types.
//
// usage: WinmdGen <Windows.winmd[;more.winmd]> <out.cs> <namespace> [--class Name]... [--interface Name]... [--delegate Name]...
//        @FILE in place of the options: the options from a file, one word on a line (the class list is longer than a command line may be)

using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using XamlShim.Abi;

if (args.Length < 3) { Console.Error.WriteLine("usage: WinmdGen <winmd> <out.cs> <namespace> [--class N] [--interface N] [--delegate N]"); return 2; }
if (args.Length == 4 && args[3].StartsWith('@')) args = [.. args[..3], .. File.ReadAllLines(args[3][1..]).Where(l => l.Length > 0)];
var gen = new Generator(args[0]);
for (int i = 3; i + 1 < args.Length; i += 2)
{
    switch (args[i])
    {
        case "--class": gen.AddClass(args[i + 1]); break;
        case "--interface": gen.AddInterface(args[i + 1]); break;
        case "--delegate": gen.AddDelegate(args[i + 1]); break;
        default: Console.Error.WriteLine($"unknown option {args[i]}"); return 2;
    }
}
/* LF line ends whatever the checkout's are: the file is pinned by its hash (packaging/tools.pin.props) */
File.WriteAllText(args[1], gen.Emit(args[2]).Replace("\r\n", "\n"));
Console.WriteLine($"{gen.InterfaceCount} interfaces, {gen.MethodCount} methods, {gen.StructCount} structs, {gen.ClassCount} classes");
return 0;

sealed class Generator
{
    /* the metadata file of the type being processed: every type is read from its own file (Windows.winmd, WinUI 2's
     * Microsoft.UI.Xaml.winmd), handles are only meaningful there */
    MetadataReader md;
    readonly Dictionary<string, (MetadataReader R, TypeDefinitionHandle H)> types = new();
    readonly HashSet<string> unknownValueTypes = new();
    readonly SortedDictionary<string, TypeDefinitionHandle> interfaces = new(StringComparer.Ordinal);
    readonly SortedDictionary<string, TypeDefinitionHandle> delegates = new(StringComparer.Ordinal);
    readonly SortedDictionary<string, TypeDefinitionHandle> structs = new(StringComparer.Ordinal);
    readonly SortedDictionary<string, ClassInfo> classes = new(StringComparer.Ordinal);
    public int InterfaceCount => interfaces.Count;
    public int StructCount => structs.Count;
    public int ClassCount => classes.Count;
    public int MethodCount;

    sealed class ClassInfo
    {
        public List<string> Interfaces = new();      // QI table: every interface instances answer to
        public string? DefaultInterface;
        public string? Base;
        public List<string> Factories = new();       // activatable with parameters
        public List<string> Statics = new();
        public List<string> Composable = new();
        public bool Activatable;                     // default constructor (IActivationFactory.ActivateInstance)
    }

    /* paths: one or more metadata files, separated by ';' (a type defined in two files is taken from the first) */
    public Generator(string paths)
    {
        md = null!;
        foreach (var path in paths.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var reader = new PEReader(File.OpenRead(path)).GetMetadataReader();
            md ??= reader;
            foreach (var h in reader.TypeDefinitions)
            {
                var t = reader.GetTypeDefinition(h);
                types.TryAdd(reader.GetString(t.Namespace) + "." + reader.GetString(t.Name), (reader, h));
            }
        }
    }

    TypeDefinitionHandle Find(string name) =>
        types.TryGetValue(name, out var t) ? t.H : throw new InvalidOperationException($"type {name} not found");

    /* run with the metadata file of a type current */
    T In<T>(string name, Func<T> f)
    {
        var saved = md;
        if (types.TryGetValue(name, out var t)) md = t.R;
        try { return f(); }
        finally { md = saved; }
    }

    void In(string name, Action f) => In<object?>(name, () => { f(); return null; });

    string FullName(EntityHandle h) => FullName(md, h);

    static string FullName(MetadataReader md, EntityHandle h)
    {
        switch (h.Kind)
        {
        case HandleKind.TypeDefinition:
            var d = md.GetTypeDefinition((TypeDefinitionHandle)h);
            return md.GetString(d.Namespace) + "." + md.GetString(d.Name);
        case HandleKind.TypeReference:
            var r = md.GetTypeReference((TypeReferenceHandle)h);
            var refName = md.GetString(r.Namespace) + "." + md.GetString(r.Name);
            /* metadata built with .NET projections names some interfaces by their projections */
            return refName switch
            {
                "System.IDisposable" => "Windows.Foundation.IClosable",
                "System.ComponentModel.INotifyPropertyChanged" => "Windows.UI.Xaml.Data.INotifyPropertyChanged",
                "System.Windows.Input.ICommand" => "Windows.UI.Xaml.Input.ICommand",
                "System.Collections.IEnumerable" => "Windows.UI.Xaml.Interop.IBindableIterable",
                "System.Collections.IList" => "Windows.UI.Xaml.Interop.IBindableVector",
                "System.Collections.Specialized.INotifyCollectionChanged" => "Windows.UI.Xaml.Interop.INotifyCollectionChanged",
                _ => refName,
            };
        case HandleKind.TypeSpecification:
            return "<generic>";
        }
        throw new InvalidOperationException(h.Kind.ToString());
    }

    static string Short(string full) => full[(full.LastIndexOf('.') + 1)..].Replace('`', '_');
    static string Ident(string full) => full.Replace("Windows.", "").Replace('.', '_').Replace('`', '_');

    bool IsInterface(TypeDefinitionHandle h) => (md.GetTypeDefinition(h).Attributes & System.Reflection.TypeAttributes.Interface) != 0;

    public void AddClass(string name)
    {
        if (classes.ContainsKey(name)) return;
        In(name, () => AddClassIn(name));
    }

    void AddClassIn(string name)
    {
        var info = new ClassInfo();
        classes[name] = info;
        var h = Find(name);
        var t = md.GetTypeDefinition(h);
        foreach (var ih in t.GetInterfaceImplementations())
        {
            var impl = md.GetInterfaceImplementation(ih);
            var iname = FullName(impl.Interface);
            if (iname == "<generic>") continue;
            if (info.DefaultInterface == null && HasAttribute(impl.GetCustomAttributes(), "DefaultAttribute"))
                info.DefaultInterface = iname;
            AddInterfaceTree(iname, info.Interfaces);
        }
        if (!t.BaseType.IsNil)
        {
            var b = FullName(t.BaseType);
            if (b != "System.Object")
            {
                info.Base = b;
                AddClass(b);
                foreach (var i in classes[b].Interfaces) if (!info.Interfaces.Contains(i)) info.Interfaces.Add(i);
            }
        }
        /* by interface name, not in the metadata's order: two servicing builds of the Windows SDK 10.0.26100 hold a
           class's attributes in different orders, and the generated file must be the same from both (its hash is
           pinned) */
        var attributes = new List<(string aname, string? first)>();
        foreach (var ah in t.GetCustomAttributes())
        {
            var a = md.GetCustomAttribute(ah);
            var aname = AttributeName(a);
            if (aname != "ActivatableAttribute" && aname != "StaticAttribute" && aname != "ComposableAttribute") continue;
            attributes.Add((aname, TypeArgument(a)));
        }
        attributes.Sort((x, y) =>
        {
            int c = string.CompareOrdinal(x.first ?? "", y.first ?? "");
            return c != 0 ? c : string.CompareOrdinal(x.aname, y.aname);
        });
        foreach (var (aname, first) in attributes)
        {
            switch (aname)
            {
            case "ActivatableAttribute":
                if (first != null) { info.Factories.Add(first); AddInterface(first); } else info.Activatable = true;
                break;
            case "StaticAttribute":
                if (first != null) { info.Statics.Add(first); AddInterface(first); }
                break;
            case "ComposableAttribute":
                if (first != null) { info.Composable.Add(first); AddInterface(first); }
                break;
            }
        }
    }

    void AddInterfaceTree(string name, List<string> into)
    {
        if (!into.Contains(name)) into.Add(name);
        AddInterface(name);
        In(name, () =>
        {
            foreach (var ih in md.GetTypeDefinition(Find(name)).GetInterfaceImplementations())
            {
                var iname = FullName(md.GetInterfaceImplementation(ih).Interface);
                if (iname != "<generic>") AddInterfaceTree(iname, into);
            }
        });
    }

    public void AddInterface(string name)
    {
        if (interfaces.ContainsKey(name)) return;
        In(name, () =>
        {
            var h = Find(name);
            if (!IsInterface(h)) throw new InvalidOperationException($"{name} is not an interface");
            interfaces[name] = h;
            foreach (var mh in md.GetTypeDefinition(h).GetMethods()) CollectTypes(md.GetMethodDefinition(mh));
        });
    }

    public void AddDelegate(string name)
    {
        if (delegates.ContainsKey(name)) return;
        In(name, () =>
        {
            var h = Find(name);
            delegates[name] = h;
            foreach (var mh in md.GetTypeDefinition(h).GetMethods())
            {
                var m = md.GetMethodDefinition(mh);
                if (md.GetString(m.Name) == "Invoke") CollectTypes(m);
            }
        });
    }

    void CollectTypes(MethodDefinition m)
    {
        var sig = m.DecodeSignature(new SigProvider(this), null);
        foreach (var p in sig.ParameterTypes.Prepend(sig.ReturnType)) NoteStruct(p);
    }

    void NoteStruct(AbiType t)
    {
        if (t.Struct == null || structs.ContainsKey(t.Struct)) return;
        In(t.Struct, () =>
        {
            var h = Find(t.Struct);
            structs[t.Struct] = h;
            foreach (var fh in md.GetTypeDefinition(h).GetFields())
            {
                var f = md.GetFieldDefinition(fh);
                NoteStruct(f.DecodeSignature(new SigProvider(this), null));
            }
        });
    }

    /* the System.Type first argument of an attribute constructor (a serialized type name), or null */
    string? TypeArgument(CustomAttribute a)
    {
        if (a.Constructor.Kind != HandleKind.MemberReference) return null;
        var ctor = md.GetMemberReference((MemberReferenceHandle)a.Constructor);
        var sig = ctor.DecodeMethodSignature(new SigProvider(this), null);
        if (sig.ParameterTypes.Length == 0 || sig.ParameterTypes[0].Cs != "TypeName") return null;   /* System.Type */
        var b = md.GetBlobReader(a.Value);
        b.ReadUInt16();
        var name = b.ReadSerializedString();
        if (name == null) return null;
        var comma = name.IndexOf(',');
        return comma < 0 ? name : name[..comma];
    }

    bool HasAttribute(CustomAttributeHandleCollection attrs, string name) =>
        attrs.Any(a => AttributeName(md.GetCustomAttribute(a)) == name);

    string AttributeName(CustomAttribute a)
    {
        EntityHandle parent = a.Constructor.Kind == HandleKind.MemberReference
            ? md.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent
            : md.GetMethodDefinition((MethodDefinitionHandle)a.Constructor).GetDeclaringType();
        return Short(FullName(parent));
    }

    Guid InterfaceGuid(TypeDefinitionHandle h)
    {
        foreach (var ah in md.GetTypeDefinition(h).GetCustomAttributes())
        {
            var a = md.GetCustomAttribute(ah);
            if (AttributeName(a) != "GuidAttribute") continue;
            var b = md.GetBlobReader(a.Value);
            b.ReadUInt16();
            uint d1 = b.ReadUInt32(); ushort d2 = b.ReadUInt16(), d3 = b.ReadUInt16();
            var rest = b.ReadBytes(8);
            return new Guid(d1, d2, d3, rest[0], rest[1], rest[2], rest[3], rest[4], rest[5], rest[6], rest[7]);
        }
        throw new InvalidOperationException("no GUID");
    }

    /* the interface a pointer of the declared type points to: an interface itself, a runtime class its default
     * interface; null for Object (IInspectable) and types without one (static classes) */
    Guid? AbiInterface(string projected) => WinRtName(projected) is var name ? In(name, () =>
    {
        if (!types.TryGetValue(name, out var t)) return (Guid?)null;
        var def = md.GetTypeDefinition(t.H);
        if ((def.Attributes & System.Reflection.TypeAttributes.Interface) != 0)
            return def.GetCustomAttributes().Any(a => AttributeName(md.GetCustomAttribute(a)) == "GuidAttribute") ? InterfaceGuid(t.H) : null;
        foreach (var ih in def.GetInterfaceImplementations())
        {
            var impl = md.GetInterfaceImplementation(ih);
            var iname = FullName(impl.Interface);
            if (!HasAttribute(impl.GetCustomAttributes(), "DefaultAttribute")) continue;
            return iname != "<generic>" ? AbiInterface(iname) : Decode(impl.Interface).Interface;
        }
        return null;
    }) : null;

    AbiType Decode(EntityHandle specification) =>
        md.GetTypeSpecification((TypeSpecificationHandle)specification).DecodeSignature(new SigProvider(this), null);

    /* a type's name in WinRT where metadata read with .NET projections has another */
    static string WinRtName(string name) => name switch
    {
        "System.Uri" => "Windows.Foundation.Uri",
        "System.Nullable`1" => "Windows.Foundation.IReference`1",
        "System.EventHandler`1" => "Windows.Foundation.EventHandler`1",
        "System.Collections.Generic.IEnumerable`1" => "Windows.Foundation.Collections.IIterable`1",
        "System.Collections.Generic.IList`1" => "Windows.Foundation.Collections.IVector`1",
        "System.Collections.Generic.IReadOnlyList`1" => "Windows.Foundation.Collections.IVectorView`1",
        "System.Collections.Generic.IDictionary`2" => "Windows.Foundation.Collections.IMap`2",
        "System.Collections.Generic.IReadOnlyDictionary`2" => "Windows.Foundation.Collections.IMapView`2",
        "System.Collections.Generic.KeyValuePair`2" => "Windows.Foundation.Collections.IKeyValuePair`2",
        _ => name.StartsWith("System.Numerics.", StringComparison.Ordinal) ? "Windows.Foundation.Numerics." + name[16..] : name,
    };

    /* the signature of a type in the IID of a generic instance (WinRT type system, "Guid generation for parameterized types"); null: not known */
    readonly Dictionary<string, string?> signatures = new();
    string? Signature(string projected)
    {
        var name = WinRtName(projected);
        if (signatures.TryGetValue(name, out var known)) return known;
        return signatures[name] = name switch
        {
            "System.Guid" => "g16",
            "System.TimeSpan" => "struct(Windows.Foundation.TimeSpan;i8)",
            "System.DateTimeOffset" => "struct(Windows.Foundation.DateTime;i8)",
            "System.Exception" => "struct(Windows.Foundation.HResult;i4)",
            "System.Runtime.InteropServices.WindowsRuntime.EventRegistrationToken" => "struct(Windows.Foundation.EventRegistrationToken;i8)",
            "System.Type" => "struct(Windows.UI.Xaml.Interop.TypeName;string;enum(Windows.UI.Xaml.Interop.TypeKind;i4))",
            _ => types.ContainsKey(name) ? In(name, () => SignatureOf(name)) : null,
        };
    }

    string? SignatureOf(string name)
    {
        var def = md.GetTypeDefinition(Find(name));
        if ((def.Attributes & System.Reflection.TypeAttributes.Interface) != 0) return PInterface.Sig(InterfaceGuid(Find(name)));
        List<string?> Fields() => def.GetFields().Select(f => md.GetFieldDefinition(f)).Where(f => (f.Attributes & System.Reflection.FieldAttributes.Static) == 0)
            .Select(f => f.DecodeSignature(new SigProvider(this), null).Signature?.Invoke()).ToList();
        switch (def.BaseType.IsNil ? "" : FullName(def.BaseType))
        {
        case "System.MulticastDelegate": return $"delegate({PInterface.Sig(InterfaceGuid(Find(name)))})";
        case "System.Enum": return Fields() is [{ } underlying] ? $"enum({name};{underlying})" : null;
        case "System.ValueType": return Fields() is { Count: > 0 } fields && !fields.Contains(null) ? $"struct({name};{string.Join(';', fields)})" : null;
        }
        foreach (var ih in def.GetInterfaceImplementations())
        {
            var impl = md.GetInterfaceImplementation(ih);
            if (!HasAttribute(impl.GetCustomAttributes(), "DefaultAttribute")) continue;
            var face = impl.Interface.Kind == HandleKind.TypeSpecification ? Decode(impl.Interface).Signature?.Invoke() : Signature(FullName(impl.Interface));
            return face == null ? null : $"rc({name};{face})";
        }
        return null;
    }

    // ---- signatures ----

    /* Kind: void, bool, prim, string, object, enum, struct, time and date (ticks here, TimeSpan and DateTimeOffset in Uno), other (what a default property body can convert) */
    public sealed record AbiType(string Cs, string? Struct = null, bool IsArray = false, bool ByRef = false, string Kind = "prim")
    {
        /* an object of a named type: the interface its pointers are (AbiInterface); results are handed out as that
         * interface, as callers use the pointer as one without asking (C++/WinRT) */
        public Guid? Interface { get; init; }

        /* the type in the IID of a generic instance (Generator.Signature) */
        public Func<string?>? Signature { get; init; }

        /* Object itself, not a generic instance (IReference<T>, whose pointer must be that interface): a string or a number is
         * the application's own object where it is known */
        public bool Plain { get; init; }

        /* the expression that hands out an object value as a result of this type */
        public string Out(string value) => Interface is { } iid
            ? $"Boxing.BoxAs({value}, new Guid(\"{iid}\"))"
            : $"Boxing.{(Plain ? "BoxObject" : "Box")}({value})";

        public string In(string name) => $"Boxing.{(Plain ? "UnboxObject" : "Unbox")}({name})";
    }

    sealed class SigProvider : ISignatureTypeProvider<AbiType, object?>
    {
        readonly Generator g;
        public SigProvider(Generator g) { this.g = g; }
        public AbiType GetPrimitiveType(PrimitiveTypeCode c) => new AbiType(c switch
        {
            PrimitiveTypeCode.Void => "void",
            PrimitiveTypeCode.Boolean => "byte",
            PrimitiveTypeCode.Char => "char",
            PrimitiveTypeCode.SByte => "sbyte",
            PrimitiveTypeCode.Byte => "byte",
            PrimitiveTypeCode.Int16 => "short",
            PrimitiveTypeCode.UInt16 => "ushort",
            PrimitiveTypeCode.Int32 => "int",
            PrimitiveTypeCode.UInt32 => "uint",
            PrimitiveTypeCode.Int64 => "long",
            PrimitiveTypeCode.UInt64 => "ulong",
            PrimitiveTypeCode.Single => "float",
            PrimitiveTypeCode.Double => "double",
            _ => "IntPtr",                       // String (HSTRING), Object (IInspectable*)
        }) with { Kind = c switch { PrimitiveTypeCode.Void => "void", PrimitiveTypeCode.Boolean => "bool",
                                    PrimitiveTypeCode.String => "string", PrimitiveTypeCode.Object => "object",
                                    _ => "prim" }, Plain = c == PrimitiveTypeCode.Object, Signature = () => c switch {
                                    PrimitiveTypeCode.Boolean => "b1", PrimitiveTypeCode.Char => "c2", PrimitiveTypeCode.Byte => "u1", PrimitiveTypeCode.SByte => "i1",
                                    PrimitiveTypeCode.Int16 => "i2", PrimitiveTypeCode.UInt16 => "u2", PrimitiveTypeCode.Int32 => "i4", PrimitiveTypeCode.UInt32 => "u4",
                                    PrimitiveTypeCode.Int64 => "i8", PrimitiveTypeCode.UInt64 => "u8", PrimitiveTypeCode.Single => "f4", PrimitiveTypeCode.Double => "f8",
                                    PrimitiveTypeCode.String => "string", PrimitiveTypeCode.Object => "cinterface(IInspectable)", _ => null } };
        public AbiType GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte kind) => Typed(FullName(r, h), kind);
        public AbiType GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte kind) => Typed(FullName(r, h), kind);
        AbiType Typed(string name, byte kind) => Named(name, kind) with { Signature = () => g.Signature(name) };
        AbiType Named(string name, byte kind)
        {
            /* the union metadata names some Windows.Foundation types by their .NET projections */
            switch (name)
            {
            case "System.Guid": return new("Guid") { Kind = "struct" };                         /* blittable, the same type in Uno */
            case "System.TimeSpan": return new("long") { Kind = "time" };                       /* Windows.Foundation.TimeSpan */
            case "System.DateTimeOffset": return new("long") { Kind = "date" };                 /* Windows.Foundation.DateTime */
            case "System.Runtime.InteropServices.WindowsRuntime.EventRegistrationToken": return new("long") { Kind = "other" };
            case "System.Exception": return new("int") { Kind = "other" };                       /* Windows.Foundation.HResult */
            case "System.Type": return new("TypeName") { Kind = "other" };                       /* Windows.UI.Xaml.Interop.TypeName */
            }
            if (name.StartsWith("System.Numerics.")) return new(name) { Kind = "struct" };       /* Windows.Foundation.Numerics: blittable, the same types in Uno */
            if (kind != (byte)SignatureTypeKind.ValueType) return new("IntPtr") { Kind = "object", Interface = g.AbiInterface(name) };
            if (!g.types.TryGetValue(name, out var t))
            {
                if (g.unknownValueTypes.Add(name)) Console.Error.WriteLine($"WinmdGen: value type {name} not in the metadata, passed as a pointer");
                return new("IntPtr") { Kind = "other" };
            }
            var def = t.R.GetTypeDefinition(t.H);
            if (def.BaseType.IsNil) return new("IntPtr") { Kind = "other" };
            if (FullName(t.R, def.BaseType) == "System.Enum")
            {
                foreach (var fh in def.GetFields())
                {
                    var f = t.R.GetFieldDefinition(fh);
                    if (t.R.GetString(f.Name) == "value__") return f.DecodeSignature(this, null) with { Kind = "enum" };
                }
                return new("int") { Kind = "enum" };
            }
            return new(Ident(name), name) { Kind = "struct" };
        }
        public AbiType GetSZArrayType(AbiType e) => new(e.Cs, e.Struct, IsArray: true);
        public AbiType GetByReferenceType(AbiType e) => e with { ByRef = true };
        public AbiType GetGenericInstantiation(AbiType t, ImmutableArray<AbiType> a)
        {
            /* a list, a reference, a delegate of a type: its interface is known by its IID, and a caller uses the pointer as that one as well */
            string? open = t.Signature?.Invoke();
            var of = a.Select(x => x.Signature?.Invoke()).ToList();
            if (open == null || of.Contains(null)) return new("IntPtr") { Kind = "object" };
            var signature = $"pinterface({open[open.IndexOf('{')..(open.IndexOf('}') + 1)]};{string.Join(';', of)})";
            return new("IntPtr") { Kind = "object", Interface = PInterface.Iid(signature), Signature = () => signature };
        }
        public AbiType GetTypeFromSpecification(MetadataReader r, object? c, TypeSpecificationHandle h, byte k) => new("IntPtr");
        public AbiType GetGenericTypeParameter(object? c, int i) => new("IntPtr");
        public AbiType GetGenericMethodParameter(object? c, int i) => new("IntPtr");
        public AbiType GetArrayType(AbiType e, ArrayShape s) => new("IntPtr");
        public AbiType GetPointerType(AbiType e) => new(e.Cs + "*");
        public AbiType GetFunctionPointerType(MethodSignature<AbiType> s) => new("IntPtr");
        public AbiType GetModifiedType(AbiType m, AbiType u, bool req) => u;
        public AbiType GetPinnedType(AbiType e) => e;
    }

    sealed class AttrProvider : ICustomAttributeTypeProvider<object?>
    {
        public object? GetPrimitiveType(PrimitiveTypeCode c) => c;
        public object? GetSystemType() => "System.Type";
        public object? GetSZArrayType(object? e) => null;
        public object? GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => "enum";
        public object? GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => "enum";
        public object? GetTypeFromSerializedName(string n) => n;
        public PrimitiveTypeCode GetUnderlyingEnumType(object? t) => PrimitiveTypeCode.Int32;
        public bool IsSystemType(object? t) => t as string == "System.Type";
    }

    // the ABI parameter list of one method: (C# parameter declarations, argument names)
    List<(string Decl, string Name, AbiType? Type)> AbiParams(MethodDefinition m)
    {
        var sig = m.DecodeSignature(new SigProvider(this), null);
        var names = new Dictionary<int, (string Name, bool Out)>();
        foreach (var ph in m.GetParameters())
        {
            var p = md.GetParameter(ph);
            names[p.SequenceNumber] = (md.GetString(p.Name), (p.Attributes & System.Reflection.ParameterAttributes.Out) != 0);
        }
        var list = new List<(string, string, AbiType?)>();
        for (int i = 0; i < sig.ParameterTypes.Length; i++)
        {
            var t = sig.ParameterTypes[i];
            var (name, isOut) = names.TryGetValue(i + 1, out var n) ? n : ($"p{i}", false);
            name = "@" + name;
            if (t.IsArray && t.ByRef) { list.Add(($"uint* {name}Length", name + "Length", null)); list.Add(($"{t.Cs}** {name}", name, null)); }
            else if (t.IsArray) { list.Add(($"uint {name}Length", name + "Length", null)); list.Add(($"{t.Cs}* {name}", name, null)); }
            else if (t.ByRef) list.Add(($"{t.Cs}* {name}", name, null));
            else list.Add(($"{t.Cs} {name}", name, t));
        }
        var ret = sig.ReturnType;
        if (ret.Cs != "void")
        {
            if (ret.IsArray) { list.Add(("uint* resultLength", "resultLength", null)); list.Add(($"{ret.Cs}** result", "result", null)); }
            else list.Add(($"{ret.Cs}* result", "result", ret));
        }
        return list;
    }

    List<(string Name, MethodDefinition Def)> Methods(TypeDefinitionHandle h)
    {
        var list = new List<(string, MethodDefinition)>();
        var seen = new HashSet<string>();
        foreach (var mh in md.GetTypeDefinition(h).GetMethods())
        {
            var m = md.GetMethodDefinition(mh);
            var name = md.GetString(m.Name);
            foreach (var ah in m.GetCustomAttributes())
            {
                var a = md.GetCustomAttribute(ah);
                if (AttributeName(a) == "OverloadAttribute" && a.DecodeValue(new AttrProvider()).FixedArguments[0].Value is string o) name = o;
            }
            while (!seen.Add(name)) name += "_";
            list.Add((name, m));
        }
        return list;
    }

    // ---- output ----

    public string Emit(string ns)
    {
        var s = new StringBuilder();
        s.AppendLine("// SPDX-License-Identifier: Apache-2.0");
        s.AppendLine("// Copyright 2026 WineExplorer contributors");
        s.AppendLine("// <auto-generated> by WinmdGen from Windows.winmd and WinUI 2's metadata: do not edit </auto-generated>");
        s.AppendLine("#pragma warning disable CS8981, CS0649, CS1591");
        s.AppendLine("using System.Runtime.CompilerServices;");
        s.AppendLine("using System.Runtime.InteropServices;");
        s.AppendLine($"namespace {ns};");
        s.AppendLine();
        foreach (var (name, h) in structs)
            In(name, () =>
            {
                s.AppendLine($"[StructLayout(LayoutKind.Sequential)] public struct {Ident(name)}");
                s.AppendLine("{");
                foreach (var fh in md.GetTypeDefinition(h).GetFields())
                {
                    var f = md.GetFieldDefinition(fh);
                    s.AppendLine($"    public {f.DecodeSignature(new SigProvider(this), null).Cs} {md.GetString(f.Name)};");
                }
                s.AppendLine("}");
            });
        s.AppendLine();
        s.AppendLine("/* the interface that a property's result, or an object of a class, is by the metadata, for the self-test */");
        s.AppendLine("[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = false)] public sealed class GivesAttribute(string iid) : Attribute { public Guid Iid => new(iid); }");
        s.AppendLine();
        s.AppendLine("public static class Iids");
        s.AppendLine("{");
        foreach (var (name, h) in interfaces)
            s.AppendLine($"    public static readonly Guid {Ident(name)} = new(\"{In(name, () => InterfaceGuid(h))}\");");
        foreach (var (name, h) in delegates)
            s.AppendLine($"    public static readonly Guid {Ident(name)} = new(\"{In(name, () => InterfaceGuid(h))}\");");
        s.AppendLine("}");
        s.AppendLine();
        foreach (var (name, h) in interfaces) In(name, () => EmitInterface(s, name, h));
        foreach (var (name, h) in delegates) In(name, () => EmitDelegate(s, name, h));
        EmitClassTable(s);
        return s.ToString();
    }

    void EmitInterface(StringBuilder s, string name, TypeDefinitionHandle h)
    {
        var id = Ident(name);
        var methods = Methods(h);
        MethodCount += methods.Count;
        s.AppendLine($"/* {name} */");
        s.AppendLine($"public unsafe interface I{id}_Abi");
        s.AppendLine("{");
        foreach (var (mname, m) in methods)
        {
            var ps = AbiParams(m);
            /* a composable factory's CreateInstance(outer, inner, instance): by default the Uno class of the same name */
            var composable = mname == "CreateInstance" && ps.Count == 3 && ps[0].Name == "@baseInterface" &&
                             ps[1].Name == "@innerInterface" && ps[2].Name == "result";
            var body = composable
                ? "=> ShimFactory.ComposeDefault(this, @baseInterface, @innerInterface, result);"
                : ComposableBody(mname, ps) ?? PropertyBody(mname, ps) ?? EventBody(mname, ps) ?? AttachedBody(mname, ps) ?? MethodBody(mname, md.GetString(m.Name), ps) ??
                  $"{{ Ccw.NotImplemented(\"{name}.{mname}\"); return unchecked((int)0x80004001); }}";
            if (mname.StartsWith("get_", StringComparison.Ordinal) && ps is [{ Name: "result", Type: { Kind: "object", Interface: { } gives } }]) s.AppendLine($"    [Gives(\"{gives}\")]");
            s.AppendLine($"    int {mname}({string.Join(", ", ps.Select(p => p.Decl))}) {body}");
            var projected = md.GetString(m.Name);
            if (projected != mname && body.Contains("Reflect.Call("))
                overloads.Add((name, mname, projected, ps.Where(p => p.Name != "result").Select(p => p.Type!.Kind switch
                {
                    "string" => "string", "bool" => "bool", "enum" => "long", "object" => "object", "time" => "TimeSpan", "date" => "DateTimeOffset", _ => p.Type.Cs,
                }).ToList()));
        }
        s.AppendLine("}");
        s.AppendLine($"public static unsafe class {id}_Vtbl");
        s.AppendLine("{");
        s.AppendLine($"    public static readonly Guid Iid = Iids.{id};");
        s.AppendLine($"    public static readonly IntPtr Vtbl = Create();");
        s.AppendLine($"    public static bool Implements(object o) => o is I{id}_Abi;");
        s.AppendLine("    static IntPtr Create()");
        s.AppendLine("    {");
        s.AppendLine($"        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof({id}_Vtbl), sizeof(IntPtr) * {6 + methods.Count});");
        s.AppendLine("        Ccw.FillInspectable(v);");
        for (int i = 0; i < methods.Count; i++)
        {
            var ps = AbiParams(methods[i].Def);
            var types = string.Join(", ", ps.Select(p => p.Decl[..p.Decl.LastIndexOf(' ')]).Prepend("IntPtr").Append("int"));
            s.AppendLine($"        v[{6 + i}] = (IntPtr)(delegate* unmanaged[Stdcall]<{types}>)&M{i};");
        }
        s.AppendLine("        return (IntPtr)v;");
        s.AppendLine("    }");
        for (int i = 0; i < methods.Count; i++)
        {
            var (mname, m) = methods[i];
            var ps = AbiParams(m);
            var decl = string.Join(", ", ps.Select(p => p.Decl).Prepend("IntPtr @this"));
            var call = string.Join(", ", ps.Select(p => p.Name));
            s.AppendLine($"    [UnmanagedCallersOnly(CallConvs = new[] {{ typeof(CallConvStdcall) }})] static int M{i}({decl})");
            s.AppendLine($"    {{ if (Ccw.Calls) Ccw.Log(\"call {name}.{mname}\"); try {{ return ((I{id}_Abi)Ccw.Target(@this)).{mname}({call}); }} catch (Exception ex__) {{ return Ccw.Fail(\"{name}.{mname}\", ex__); }} }}");
        }
        s.AppendLine("}");
        s.AppendLine($"public static unsafe class {id}_Call");
        s.AppendLine("{");
        for (int i = 0; i < methods.Count; i++)
        {
            var (mname, m) = methods[i];
            var ps = AbiParams(m);
            var types = string.Join(", ", ps.Select(p => p.Decl[..p.Decl.LastIndexOf(' ')]).Prepend("IntPtr").Append("int"));
            var decl = string.Join(", ", ps.Select(p => p.Decl).Prepend("IntPtr @this"));
            var call = string.Join(", ", ps.Select(p => p.Name).Prepend("@this"));
            s.AppendLine($"    public static int {mname}({decl}) => ((delegate* unmanaged[Stdcall]<{types}>)(*(IntPtr**)@this)[{6 + i}])({call});");
        }
        s.AppendLine("}");
        s.AppendLine();
    }

    static string Ticks(AbiType t, string value) => $"Boxing.{(t.Kind == "time" ? "TimeTicks" : "DateTicks")}({value})";
    static string OfTicks(AbiType t, string value) => t.Kind == "time" ? $"TimeSpan.FromTicks({value})" : $"Boxing.FromDateTime({value})";

    /* a default body for a property accessor: the Uno object's property of the same name (Reflect, XamlShim) */
    static string? PropertyBody(string mname, List<(string Decl, string Name, AbiType? Type)> ps)
    {
        if (ps.Count != 1 || ps[0].Type is not { } t || mname.Length < 5) return null;
        var prop = mname[4..];
        if (mname.StartsWith("get_") && ps[0].Name == "result")
            return t.Kind switch
            {
                "string" => $"{{ *result = HString.Create((string?)Reflect.Get(this, \"{prop}\") ?? \"\"); return 0; }}",
                "bool" => $"{{ *result = (byte)(Reflect.Get(this, \"{prop}\") is true ? 1 : 0); return 0; }}",
                "prim" => $"{{ *result = ({t.Cs})System.Convert.ChangeType(Reflect.Get(this, \"{prop}\")!, typeof({t.Cs}), System.Globalization.CultureInfo.InvariantCulture); return 0; }}",
                "enum" => $"{{ *result = unchecked(({t.Cs})Reflect.GetInteger(this, \"{prop}\")); return 0; }}",
                "object" => $"{{ *result = {t.Out($"Reflect.Get(this, \"{prop}\")")}; return 0; }}",
                "struct" => $"{{ *result = Reflect.GetStruct<{t.Cs}>(this, \"{prop}\"); return 0; }}",
                "time" or "date" => $"{{ *result = {Ticks(t, $"Reflect.Get(this, \"{prop}\")")}; return 0; }}",
                _ => null,
            };
        if (mname.StartsWith("put_") && ps[0].Name == "@value")
            return t.Kind switch
            {
                "string" => $"{{ Reflect.Set(this, \"{prop}\", HString.Read(@value)); return 0; }}",
                "bool" => $"{{ Reflect.Set(this, \"{prop}\", @value != 0); return 0; }}",
                "prim" => $"{{ Reflect.Set(this, \"{prop}\", @value); return 0; }}",
                "enum" => $"{{ Reflect.Set(this, \"{prop}\", (long)@value); return 0; }}",
                "object" => $"{{ Reflect.Set(this, \"{prop}\", {t.In("@value")}); return 0; }}",
                "struct" => $"{{ Reflect.SetStruct(this, \"{prop}\", @value); return 0; }}",
                "time" or "date" => $"{{ Reflect.Set(this, \"{prop}\", {OfTicks(t, "@value")}); return 0; }}",
                _ => null,
            };
        return null;
    }

    /* a default body for an attached property of a statics interface (AutomationProperties.SetName(element, value),
     * GetName(element)): the Uno class's static SetX or GetX (Reflect, XamlShim) */
    static string? AttachedBody(string mname, List<(string Decl, string Name, AbiType? Type)> ps)
    {
        if (ps.Count != 2 || ps[0].Type is not { Kind: "object" } || ps[1].Type is not { } t || mname.Length < 4) return null;
        var prop = mname[3..];
        if (mname.StartsWith("Get") && ps[1].Name == "result")
        {
            var get = $"Reflect.GetAttached(this, \"{prop}\", {ps[0].Name})";
            return t.Kind switch
            {
                "string" => $"{{ *result = HString.Create((string?){get} ?? \"\"); return 0; }}",
                "bool" => $"{{ *result = (byte)({get} is true ? 1 : 0); return 0; }}",
                "prim" => $"{{ *result = ({t.Cs})System.Convert.ChangeType({get}!, typeof({t.Cs}), System.Globalization.CultureInfo.InvariantCulture); return 0; }}",
                "enum" => $"{{ *result = unchecked(({t.Cs})System.Convert.ToInt64({get}, System.Globalization.CultureInfo.InvariantCulture)); return 0; }}",
                "object" => $"{{ *result = {t.Out(get)}; return 0; }}",
                "struct" => $"{{ *result = {get} is {{ }} v__ ? ({t.Cs})StructConvert.ToAbi(v__, typeof({t.Cs})) : default; return 0; }}",
                "time" or "date" => $"{{ *result = {Ticks(t, get)}; return 0; }}",
                _ => null,
            };
        }
        if (mname.StartsWith("Set") && ps[1].Name == "@value")
        {
            var value = t.Kind switch
            {
                "string" => "HString.Read(@value)",
                "bool" => "@value != 0",
                "prim" => "@value",
                "enum" => "(long)@value",
                "object" => t.In("@value"),
                "struct" => "@value",
                "time" or "date" => OfTicks(t, "@value"),
                _ => null,
            };
            return value == null ? null : $"{{ Reflect.SetAttached(this, \"{prop}\", {ps[0].Name}, {value}); return 0; }}";
        }
        return null;
    }

    /* a default body for any other method: the Uno method of the same name and parameter count (Reflect.Call, XamlShim;
     * projected: the name in the metadata, which an overload has beside its name in the ABI, ScrollIntoViewWithAlignment):
     * a static method for a statics interface, the Uno object's method otherwise. Methods with out, by-ref or array
     * parameters and asynchronous ones (Uno's .NET tasks are not WinRT async operations) keep no body. */
    static string? MethodBody(string mname, string projected, List<(string Decl, string Name, AbiType? Type)> ps)
    {
        if (projected.EndsWith("Async", StringComparison.Ordinal) || ps.Any(p => p.Type == null)) return null;
        var hasResult = ps.Count > 0 && ps[^1].Name == "result";
        var inputs = hasResult ? ps.Take(ps.Count - 1).ToList() : ps;
        if (Arguments(inputs) is not { } args) return null;
        var call = $"Reflect.Call(this, \"{projected}\", new object?[] {{ {string.Join(", ", args)} }})";
        if (!hasResult) return $"{{ {call}; return 0; }}";
        var t = ps[^1].Type!;
        return t.Kind switch
        {
            "string" => $"{{ *result = HString.Create((string?){call} ?? \"\"); return 0; }}",
            "bool" => $"{{ *result = (byte)({call} is true ? 1 : 0); return 0; }}",
            "prim" => $"{{ *result = ({t.Cs})System.Convert.ChangeType({call}!, typeof({t.Cs}), System.Globalization.CultureInfo.InvariantCulture); return 0; }}",
            "enum" => $"{{ *result = unchecked(({t.Cs})System.Convert.ToInt64({call}, System.Globalization.CultureInfo.InvariantCulture)); return 0; }}",
            "object" => $"{{ *result = {t.Out(call)}; return 0; }}",
            "struct" => $"{{ *result = {call} is {{ }} v__ ? ({t.Cs})StructConvert.ToAbi(v__, typeof({t.Cs})) : default; return 0; }}",
            "time" or "date" => $"{{ *result = {Ticks(t, call)}; return 0; }}",
            _ => null,
        };
    }

    /* the parameters as objects, for the methods that take them by reflection; null if one has no such form */
    static List<string>? Arguments(List<(string Decl, string Name, AbiType? Type)> inputs)
    {
        var args = new List<string>();
        foreach (var p in inputs)
        {
            var arg = p.Type?.Kind switch
            {
                "string" => $"HString.Read({p.Name})",
                "bool" => $"{p.Name} != 0",
                "prim" => $"(object){p.Name}",
                "enum" => $"(long){p.Name}",
                "object" => p.Type.In(p.Name),
                "struct" => $"(object){p.Name}",
                "time" or "date" => OfTicks(p.Type, p.Name),
                _ => null,
            };
            if (arg == null) return null;
            args.Add(arg);
        }
        return args;
    }

    /* a composable factory's method with arguments (CreateInstanceWithOwner(owner, outer, inner, instance)): the Uno class's constructor
     * that takes them */
    static string? ComposableBody(string mname, List<(string Decl, string Name, AbiType? Type)> ps)
    {
        if (!mname.StartsWith("CreateInstance", StringComparison.Ordinal) || ps.Count < 4 || ps[^3].Name != "@baseInterface" || ps[^2].Name != "@innerInterface" ||
            ps[^1].Name != "result" || Arguments(ps.Take(ps.Count - 3).ToList()) is not { } args) return null;
        return $"=> ShimFactory.ComposeWith(this, new object?[] {{ {string.Join(", ", args)} }}, @baseInterface, @innerInterface, result);";
    }

    /* a default body for an event accessor: the Uno object's event of the same name (Events, XamlShim) */
    static string? EventBody(string mname, List<(string Decl, string Name, AbiType? Type)> ps)
    {
        if (mname.StartsWith("add_") && ps.Count == 2 && ps[0].Name == "@handler" && ps[1].Name == "result")
            return $"=> Events.Add(this, \"{mname[4..]}\", @handler, result);";
        if (mname.StartsWith("remove_") && ps.Count == 1 && ps[0].Name == "@token")
            return $"=> Events.Remove(this, \"{mname[7..]}\", @token);";
        return null;
    }

    void EmitDelegate(StringBuilder s, string name, TypeDefinitionHandle h)
    {
        var id = Ident(name);
        foreach (var mh in md.GetTypeDefinition(h).GetMethods())
        {
            var m = md.GetMethodDefinition(mh);
            if (md.GetString(m.Name) != "Invoke") continue;
            var ps = AbiParams(m);
            var types = string.Join(", ", ps.Select(p => p.Decl[..p.Decl.LastIndexOf(' ')]).Prepend("IntPtr").Append("int"));
            var decl = string.Join(", ", ps.Select(p => p.Decl).Prepend("IntPtr @this"));
            var call = string.Join(", ", ps.Select(p => p.Name).Prepend("@this"));
            s.AppendLine($"/* delegate {name} */");
            s.AppendLine($"public static unsafe class {id}_Call");
            s.AppendLine("{");
            s.AppendLine($"    public static int Invoke({decl}) => ((delegate* unmanaged[Stdcall]<{types}>)(*(IntPtr**)@this)[3])({call});");
            s.AppendLine("}");
        }
    }

    /* the overloaded methods with a generated body, called by a name Uno has several methods of (SelfTest) */
    readonly List<(string Interface, string Abi, string Method, List<string> Arguments)> overloads = new();

    void EmitClassTable(StringBuilder s)
    {
        var rows = new List<string>();
        /* Each entry is a method of its own, called when the class is first used. One initializer with every table in it has a
         * local for each: with 872 classes the JIT gave it a frame of a megabyte, the whole stack of a program's main thread; and
         * it built the vtables of every class at the start of every application. */
        const string entry = "(Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]";
        s.AppendLine("public static class ClassTable");
        s.AppendLine("{");
        void Table(string field, Func<ClassInfo, IEnumerable<string>> list)
        {
            s.AppendLine($"    static readonly Dictionary<string, Func<{entry}>> {field}Makers = new()");
            s.AppendLine("    {");
            foreach (var (name, info) in classes)
                s.AppendLine($"        [\"{name}\"] = static () => new (Guid, IntPtr, Func<object, bool>)[] {{ {string.Join(", ", list(info).Select(i => $"({Ident(i)}_Vtbl.Iid, {Ident(i)}_Vtbl.Vtbl, {Ident(i)}_Vtbl.Implements)"))} }},");
            s.AppendLine("    };");
            s.AppendLine($"    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, {entry}?> {field}Made = new();");
            s.AppendLine($"    public static {entry}? {field}(string name) => {field}Made.GetOrAdd(name, static n => {field}Makers.TryGetValue(n, out var make) ? make() : null);");
        }
        s.AppendLine("    /* runtime class -> the vtables of every interface its instances answer to, default interface first; null: no such class */");
        Table("Interfaces", info => info.Interfaces.OrderBy(i => i == info.DefaultInterface ? 0 : 1));
        s.AppendLine("    /* runtime class -> the interfaces of its activation factory (factories, statics, composable factories) */");
        Table("Factory", info => info.Factories.Concat(info.Statics).Concat(info.Composable));
        s.AppendLine("    /* overloaded methods whose generated body calls Uno by the method's name: the shim and the interface that have it,");
        s.AppendLine("       its name there, the runtime class, Uno's name and the arguments' types as Reflect.Call gets them */");
        s.AppendLine("    public static IEnumerable<(Type Shim, Type Interface, string Abi, string Class, string Method, Type[] Arguments)> Overloads()");
        s.AppendLine("    {");
        foreach (var (iface, abi, method, arguments) in overloads)
            foreach (var (name, info) in classes)
            {
                var isStatic = info.Statics.Contains(iface);
                if (!isStatic && (!info.Interfaces.Contains(iface) || info.Base != null && classes[info.Base].Interfaces.Contains(iface))) continue;
                rows.Add($"(typeof({Ident(name)}{(isStatic ? "_Factory" : "")}), typeof(I{Ident(iface)}_Abi), \"{abi}\", \"{name}\", \"{method}\", " +
                         $"new Type[] {{ {string.Join(", ", arguments.Select(a => $"typeof({a})"))} }})");
            }
        /* in small methods, for the same reason */
        const int portion = 40;
        for (int i = 0; i * portion < rows.Count; i++) s.AppendLine($"        foreach (var o in Overloads{i}()) yield return o;");
        s.AppendLine("    }");
        for (int i = 0; i * portion < rows.Count; i++)
        {
            s.AppendLine($"    static (Type, Type, string, string, string, Type[])[] Overloads{i}() => new (Type, Type, string, string, string, Type[])[]");
            s.AppendLine("    {");
            foreach (var row in rows.Skip(i * portion).Take(portion)) s.AppendLine($"        {row},");
            s.AppendLine("    };");
        }
        s.AppendLine("    public static readonly HashSet<string> DefaultActivatable = new() { " +
                     string.Join(", ", classes.Where(c => c.Value.Activatable).Select(c => $"\"{c.Key}\"")) + " };");
        s.AppendLine("}");
        s.AppendLine();
        // one partial class per runtime class, mirroring the runtime class hierarchy, and one per activation factory
        foreach (var (name, info) in classes)
        {
            var own = info.Interfaces.Where(i => info.Base == null || !classes[info.Base].Interfaces.Contains(i)).Select(i => $"I{Ident(i)}_Abi");
            var bases = new[] { info.Base != null ? Ident(info.Base) : "ShimObject" }.Concat(own);
            if (AbiInterface(name) is { } gives) s.AppendLine($"[Gives(\"{gives}\")]");
            s.AppendLine($"public partial class {Ident(name)} : {string.Join(", ", bases)}");
            s.AppendLine("{");
            s.AppendLine($"    public override string RuntimeClassName => \"{name}\";");
            s.AppendLine("}");
            var fbases = info.Factories.Concat(info.Statics).Concat(info.Composable).Select(i => $"I{Ident(i)}_Abi").Prepend("ShimFactory");
            s.AppendLine($"public partial class {Ident(name)}_Factory : {string.Join(", ", fbases)}");
            s.AppendLine("{");
            s.AppendLine($"    public override string ClassName => \"{name}\";");
            s.AppendLine("}");
        }
        s.AppendLine("public static class FactoryTable");
        s.AppendLine("{");
        s.AppendLine("    public static readonly Dictionary<string, Func<ShimFactory>> Create = new()");
        s.AppendLine("    {");
        foreach (var name in classes.Keys) s.AppendLine($"        [\"{name}\"] = () => new {Ident(name)}_Factory(),");
        s.AppendLine("    };");
        s.AppendLine("}");
    }
}
