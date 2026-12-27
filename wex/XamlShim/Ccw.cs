// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Native-callable wrappers (CCWs) for the Windows.UI.Xaml ABI. Every managed ShimObject gets one CcwState: a strong
// GCHandle (the experiment never frees objects), a reference count, and one 16-byte native block per interface:
// [vtable][GCHandle]. The vtables come from the generated code (Abi.g.cs); slots 0 to 5 (IUnknown, IInspectable) are
// filled here. Aggregation: a composable class created with an outer object (the application's App or MainPage)
// forwards QueryInterface, AddRef and Release of every interface block to the outer; the outer holds the separate
// non-delegating inner block, which answers queries itself.
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XamlShim.Abi;

public abstract class ShimObject
{
    public virtual string RuntimeClassName => GetType().Name;
    /* the Uno object behind it (elements, event arguments, ...); null for shims that are not over one */
    public object? UnoObject;
    /* the interfaces of an object that is not a runtime class of the generated table (delegates, view sources) */
    internal virtual (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => null;
    /* the class's default interface where the generated table does not say it: null is the first generated interface (that
     * is the metadata's default), or the first of CustomInterfaces without any. A list class's is its vector. */
    internal virtual Guid? DefaultInterface => null;
    internal CcwState? CcwData;
    /* the vector of a list class that has no interface but its list's (Boxing.ListOf) */
    internal VectorShim? ListVector;
}

/* an activation factory: IActivationFactory plus the factory, statics and composable interfaces of one class */
public abstract class ShimFactory : ShimObject
{
    public abstract string ClassName { get; }
    public override string RuntimeClassName => ClassName;
    /* default construction: the Uno class of the same name (Windows.UI.Xaml.X is Microsoft.UI.Xaml.X) */
    public virtual unsafe int ActivateInstance(IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (CreateUno(ClassName) is not { } uno)
        {
            Ccw.NotImplemented(ClassName + ".ActivateInstance");
            return unchecked((int)0x80004001);
        }
        *result = Ccw.GetDefault(Shim.For(uno));
        return 0;
    }

    /* the generated default of every composable factory's CreateInstance(outer, inner, instance) */
    public static unsafe int ComposeDefault(object factory, IntPtr outer, IntPtr* inner, IntPtr* result)
    {
        var f = (ShimFactory)factory;
        *result = IntPtr.Zero;
        if (inner != null) *inner = IntPtr.Zero;
        if (CreateUno(f.ClassName, outer != IntPtr.Zero) is not { } uno)
        {
            Ccw.NotImplemented(f.ClassName + " factory CreateInstance");
            return unchecked((int)0x80004001);
        }
        int hr = Shim.Compose(Shim.For(uno), outer, inner, result);
        if (hr >= 0 && outer != IntPtr.Zero) NativeControls.ComposedInCode(uno, outer);
        return hr;
    }

    /* and of its CreateInstanceWithX(arguments, outer, inner, instance): the peer of an element (FrameworkElementAutomationPeer(owner)) */
    public static unsafe int ComposeWith(object factory, object?[] args, IntPtr outer, IntPtr* inner, IntPtr* result)
    {
        var f = (ShimFactory)factory;
        *result = IntPtr.Zero;
        if (inner != null) *inner = IntPtr.Zero;
        if (UnoTypeOf(f.ClassName) is not { IsAbstract: false } type || Reflect.Construct(type, args) is not { } uno)
        {
            Ccw.NotImplemented($"{f.ClassName} factory CreateInstance with {args.Length} arguments ({string.Join(", ", args.Select(a => a?.GetType().Name ?? "null"))})");
            return unchecked((int)0x80004001);
        }
        WinUi2.Made(f.ClassName);
        return Shim.Compose(Shim.For(uno), outer, inner, result);
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Type?> unoTypes = new();

    /* the Uno class of a runtime class name, or null */
    public static Type? UnoTypeOf(string className)
    {
        /* Windows.UI.Text classes served by Windows.UI.Xaml.dll (FontWeights) are Uno's Microsoft.UI.Text ones */
        const string prefix = "Windows.UI.Xaml.", winui2 = "Microsoft.UI.Xaml.", text = "Windows.UI.Text.";
        if (!className.StartsWith(prefix, StringComparison.Ordinal) && !className.StartsWith(winui2, StringComparison.Ordinal) &&
            !className.StartsWith(text, StringComparison.Ordinal)) return null;
        return unoTypes.GetOrAdd(className, name =>
        {
            var unoName = name.StartsWith(winui2, StringComparison.Ordinal) ? name :
                          name.StartsWith(text, StringComparison.Ordinal) ? "Microsoft.UI.Text." + name[text.Length..] :
                          "Microsoft.UI.Xaml." + name[prefix.Length..];
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (!assembly.IsDynamic && assembly.GetType(unoName) is { } t)
                    return t;
            return null;
        });
    }

    /* derived: a class of the application, made by its own code, is to stand over it */
    public static object? CreateUno(string className, bool derived = false)
    {
        /* Windows.UI.Xaml.X is Uno's Microsoft.UI.Xaml.X; WinUI 2's Microsoft.UI.Xaml.X is Uno's class of that name */
        const string prefix = "Windows.UI.Xaml.", winui2 = "Microsoft.UI.Xaml.";
        if (!className.StartsWith(prefix, StringComparison.Ordinal) && !className.StartsWith(winui2, StringComparison.Ordinal)) return null;
        if (className == "Windows.UI.Xaml.Controls.ItemsWrapGrid") return new WrapGridPanel();     /* Uno's lays out nothing */
        WinUi2.Made(className);
        var type = unoTypes.GetOrAdd(className, name =>
        {
            var unoName = name.StartsWith(winui2, StringComparison.Ordinal) ? name : "Microsoft.UI.Xaml." + name[prefix.Length..];
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (!assembly.IsDynamic && assembly.GetType(unoName) is { } t)
                    return t;
            return null;
        });
        if (type == null) return null;
        /* an application control's stand-in being constructed is the object its base class composes over (the base
         * may have no public constructor, as Control has not) */
        if (NativeControls.TakePending(type) is { } pending) return pending;
        var made = type == typeof(Microsoft.UI.Xaml.StateTriggerBase) ? new CodeStateTrigger() :   /* derived from in code */
                   derived && type == typeof(Microsoft.UI.Xaml.Media.Imaging.BitmapSource) ? new BitmapSourceStandIn() :
                   derived && NativeControls.CodeType(type) is { } own ? Activator.CreateInstance(own) :
                   !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance(type) : null;
        if (made != null) NativeControls.Made(made);
        return made;
    }
}

internal sealed unsafe class CcwState
{
    public readonly ShimObject Managed;
    public readonly GCHandle Handle;
    public int Refs;
    /* the outer object, in native memory: every block points to it (block[2]), so the native AddRef and Release
     * (Ccw.NativeRefThunks) can forward to it without entering managed code */
    public readonly IntPtr* OuterCell = (IntPtr*)NativeMemory.AllocZeroed((nuint)sizeof(IntPtr));
    public IntPtr Outer { get => *OuterCell; set => *OuterCell = value; }
    public IntPtr Inner;                              /* the non-delegating block, when aggregated */
    public readonly ConcurrentDictionary<Guid, IntPtr> Blocks = new();
    public readonly (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[] Table;
    /* the default interface: what an application gets for a value of the class, and calls without asking for it */
    public readonly (Guid Iid, IntPtr Vtbl) Default;

    public CcwState(ShimObject managed)
    {
        Managed = managed;
        Handle = GCHandle.Alloc(this);
        if (managed is ShimFactory f)
        {
            var list = new List<(Guid, IntPtr, Func<object, bool>)> { (Ccw.IID_IActivationFactory, Ccw.ActivationFactoryVtbl, _ => true) };
            if (ClassTable.Factory(f.ClassName) is { } t) list.AddRange(t);
            Table = list.ToArray();
        }
        else
        {
            /* a runtime class's generated interfaces, then those written by hand (a generic IMap<K,V>, ...) */
            Table = ClassTable.Interfaces(managed.RuntimeClassName) ?? [];
            var first = managed.DefaultInterface ?? (Table.Length > 0 ? Table[0].Iid : null);
            if (managed.CustomInterfaces is { } custom)
                Table = [.. custom, .. Table];   /* the hand-written one first, where a class has both */
            /* a list class of the framework (InlineCollection, ColumnDefinitionCollection): its default interface is IVector<T>,
             * and an application calls that on the pointer it gets without asking */
            if (Table.Length == 0 && managed.UnoObject is System.Collections.IEnumerable list and not string)
            {
                if ((managed.ListVector = Boxing.ListOf(list)) is { } vector) (Table, first) = (vector.ListInterfaces, first ?? vector.DefaultInterface);
                else Ccw.Log($"{managed.RuntimeClassName} has no list interface");
            }
            foreach (var (iid, vtbl, _) in Table)
                if (first == null || iid == first) { Default = (iid, vtbl); break; }
        }
        if (Default.Vtbl == IntPtr.Zero) Default = Table.Length > 0 ? (Table[0].Iid, Table[0].Vtbl) : (Ccw.IID_IInspectable, Ccw.InspectableVtbl);
    }

    /* the object's weak reference (IWeakReference): its own block, which answers only for itself */
    public IntPtr WeakReference => Blocks.GetOrAdd(Ccw.IID_IWeakReference, _ =>
    {
        var p = (IntPtr*)NativeMemory.Alloc(24);
        p[0] = Ccw.WeakReferenceVtbl;
        p[1] = GCHandle.ToIntPtr(Handle);
        p[2] = (IntPtr)OuterCell;
        return (IntPtr)p;
    });

    public IntPtr Block(Guid iid, IntPtr vtbl) => Blocks.GetOrAdd(iid, _ =>
    {
        var p = (IntPtr*)NativeMemory.Alloc(24);
        p[0] = vtbl;
        p[1] = GCHandle.ToIntPtr(Handle);
        p[2] = (IntPtr)OuterCell;
        return (IntPtr)p;
    });

    /* the identity (IUnknown): the block of the default interface */
    public IntPtr Identity => Block(Default.Iid, Default.Vtbl);

    /* IInspectable has a block of its own, as on Windows, where the IInspectable of an element (an event's sender, an
     * object property) is not the pointer of its default interface: C++/CX compares such pointers directly */
    /* Its table is the default interface's, though: .NET Native makes the RCW of an object it first met as an Object
     * (an IComponentConnector.Connect target) from that pointer and later calls the class's members on it, as the
     * default interface (the pointer of a C++ object's IInspectable is that of its first interface). */
    public IntPtr Inspectable => Block(Ccw.IID_IInspectable, Default.Vtbl);

    public bool Has(Guid iid)
    {
        foreach (var (i, _, _) in Table)
            if (i == iid) return true;
        return false;
    }

    public int LocalQuery(Guid iid, IntPtr* result)
    {
        *result = IntPtr.Zero;
        if (iid == Ccw.IID_IInspectable)
            *result = Inspectable;
        else if (iid == Ccw.IID_IUnknown || iid == Ccw.IID_IAgileObject || iid == Ccw.IID_IShimObject)
            *result = iid == Ccw.IID_IUnknown && Inner != IntPtr.Zero ? Inner : Identity;
        else if (iid == Ccw.IID_IWeakReferenceSource)
            *result = Block(iid, Ccw.WeakReferenceSourceVtbl);
        else
        {
            foreach (var (i, vtbl, _) in Table)
                if (i == iid) { *result = Block(i, vtbl); break; }
        }
        if (*result == IntPtr.Zero)
        {
            if (Ccw.Calls) Ccw.Log($"QI {Managed.RuntimeClassName} {iid}: no interface");
            else Ccw.Trace($"QI {Managed.RuntimeClassName} {iid}: no interface");
            return unchecked((int)0x80004002);
        }
        if (Ccw.Calls) Ccw.Log($"QI {Managed.RuntimeClassName} {iid}: ok {*result:x}");
        /* COM aggregation: the reference goes where the returned pointer's Release will go, which for every block but
         * the non-delegating inner one is the outer object */
        if (Outer != IntPtr.Zero && *result != Inner) Ccw.ComAddRef(Outer);
        else Interlocked.Increment(ref Refs);
        return 0;
    }
}

public static unsafe class Ccw
{
    public static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IID_IInspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
    public static readonly Guid IID_IAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");
    public static readonly Guid IID_IActivationFactory = new("00000035-0000-0000-C000-000000000046");
    public static readonly Guid IID_IWeakReference = new("00000037-0000-0000-C000-000000000046");
    public static readonly Guid IID_IWeakReferenceSource = new("00000038-0000-0000-C000-000000000046");
    /* private: answered only by our objects, so an outer object forwards it to its inner shim */
    public static readonly Guid IID_IShimObject = new("6d1f8a0e-3a52-4c55-9b0e-57696e655845");

    static readonly ConditionalWeakTable<object, ShimObject> wrappers = new();
    static readonly string logPath = Path.Combine(Path.GetTempPath(), "xamlshim.txt");
    static readonly object logLock = new();
    public static bool Tracing = Environment.GetEnvironmentVariable("XAMLSHIM_TRACE") == "1";
    /* every call into a generated interface, by name (XAMLSHIM_CALLS=1): which members an application uses */
    public static bool Calls = Environment.GetEnvironmentVariable("XAMLSHIM_CALLS") == "1";
    /* every managed exception where it is thrown, with its stack (XAMLSHIM_FIRSTCHANCE=1): exceptions the framework
     * catches itself and an application then trips over */
    static readonly bool firstChance = WatchFirstChance();
    [ThreadStatic] static bool inFirstChance;

    static bool WatchFirstChance()
    {
        if (Environment.GetEnvironmentVariable("XAMLSHIM_FIRSTCHANCE") != "1") return false;
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (inFirstChance) return;
            inFirstChance = true;
            try { Log($"first-chance {e.Exception.GetType().Name}: {e.Exception.Message}\n{Environment.StackTrace}"); }
            catch { }
            finally { inFirstChance = false; }
        };
        return true;
    }

    static long loggedSecond;
    /* XAMLSHIM_TICKS=1: each line with the tick count, seconds and milliseconds as in Wine's trace (WINEDEBUG=+timestamp) */
    static readonly bool Ticks = Environment.GetEnvironmentVariable("XAMLSHIM_TICKS") == "1";

    public static void Log(string line)
    {
        /* never throws: it is called where an exception would leave an ABI method (Fail, the calls log), and the file
         * may be in use by another XamlShim process or the disk full */
        try
        {
            lock (logLock)
            {
                /* with the calls, a line for each new second: how long an application waited */
                var second = Environment.TickCount64 / 1000;
                var time = Calls && second != loggedSecond ? $"0: time {DateTime.Now:HH:mm:ss}{Environment.NewLine}" : "";
                loggedSecond = second;
                var tick = Ticks ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Environment.TickCount64 / 1000.0:F3} ") : "";
                File.AppendAllText(logPath, $"{time}{tick}{Environment.CurrentManagedThreadId}: {line}{Environment.NewLine}");
            }
        }
        catch (Exception) { }
    }
    public static void Trace(string line) { if (Tracing) Log(line); }
    public static void NotImplemented(string what) => Log("not implemented: " + what);
    public static int Fail(string what, Exception e)
    {
        /* Uno's own, or Reflect's (which has logged the member already): the caller's name and where it was thrown */
        if (e is NotImplementedException)
        {
            Log($"not implemented, passed on by {what}: {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
            return unchecked((int)0x80004001);
        }
        Log($"exception in {what}: {e}");
        /* a member called by reflection: the application gets its exception's own result (E_INVALIDARG for an
         * ArgumentException), not COR_E_TARGETINVOCATION. The .NET results are passed as they are: an
         * ArgumentOutOfRangeException is 0x80131502 here, not E_BOUNDS (only the collections map that one) */
        while (e is System.Reflection.TargetInvocationException { InnerException: { } inner }) e = inner;
        if (e is NotImplementedException) return unchecked((int)0x80004001);
        return e.HResult != 0 ? e.HResult : unchecked((int)0x80004005);
    }

    // ---- vtables ----

    /* before the vtables, which take them (static fields are set in order) */
    static readonly (IntPtr AddRef, IntPtr Release, IntPtr One) nativeRefs = NativeRefThunks();
    static readonly IntPtr queryStub = QueryStub();
    public static readonly IntPtr InspectableVtbl = MakeVtbl(0);
    public static readonly IntPtr ActivationFactoryVtbl = MakeVtbl(1);
    static readonly IntPtr innerVtbl = MakeInner();
    public static readonly IntPtr WeakReferenceSourceVtbl = MakeWeakReferenceSource();
    public static readonly IntPtr WeakReferenceVtbl = MakeWeakReference();

    /* IWeakReferenceSource (IUnknown, GetWeakReference): QueryInterface and the references are the object's */
    static IntPtr MakeWeakReferenceSource()
    {
        /* FillInspectable writes six slots; this table has four */
        var six = stackalloc IntPtr[6];
        FillInspectable(six);
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(Ccw), sizeof(IntPtr) * 4);
        v[0] = six[0]; v[1] = six[1]; v[2] = six[2];
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetWeakReference;
        return (IntPtr)v;
    }

    /* IWeakReference (IUnknown, Resolve): its own identity. Shim objects are never freed in the experiment, so Resolve
     * always finds the object; it asks the object (its outer object, when aggregated) for the interface. */
    static IntPtr MakeWeakReference()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(Ccw), sizeof(IntPtr) * 4);
        v[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&WeakQuery;
        v[1] = nativeRefs.One != IntPtr.Zero ? nativeRefs.One : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&WeakAddRef;
        v[2] = nativeRefs.One != IntPtr.Zero ? nativeRefs.One : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&WeakAddRef;
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&Resolve;
        return (IntPtr)v;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetWeakReference(IntPtr block, IntPtr* result)
    {
        *result = State(block).WeakReference;
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int WeakQuery(IntPtr block, Guid* iid, IntPtr* result)
    {
        if (*iid == IID_IUnknown || *iid == IID_IWeakReference || *iid == IID_IAgileObject) { *result = block; return 0; }
        *result = IntPtr.Zero;
        return unchecked((int)0x80004002);
    }
    /* the weak reference is never freed either: AddRef and Release do nothing */
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint WeakAddRef(IntPtr block) => 1;
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Resolve(IntPtr block, Guid* iid, IntPtr* result)
    {
        var s = State(block);
        if (s.Outer != IntPtr.Zero) return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)s.Outer)[0])(s.Outer, iid, result);
        return s.LocalQuery(*iid, result);
    }
    public static IntPtr QueryThunk => queryStub != IntPtr.Zero ? queryStub : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&Query;

    /* QueryInterface in machine code: QueryFrom with one argument more, the address the call came from (WinUi2.Foreign). Zero on a processor it is not
     * written for: Query then. */
    static IntPtr QueryStub()
    {
        var target = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, IntPtr, int>)&QueryFrom;
        byte[]? code = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => [
                0x4C, 0x8B, 0x0C, 0x24,                              /* mov r9, [rsp]       the return address */
                0x48, 0xB8, .. BitConverter.GetBytes((long)target),  /* mov rax, target */
                0xFF, 0xE0 ],                                        /* jmp rax */
            Architecture.X86 => [
                0xFF, 0x34, 0x24,                                    /* push [esp]          the return address */
                0xFF, 0x74, 0x24, 0x10,                              /* push [esp+16]       result */
                0xFF, 0x74, 0x24, 0x10,                              /* push [esp+16]       iid */
                0xFF, 0x74, 0x24, 0x10,                              /* push [esp+16]       this */
                0xB8, .. BitConverter.GetBytes((int)target),         /* mov eax, target */
                0xFF, 0xD0,                                          /* call eax            takes its four arguments off */
                0xC2, 0x0C, 0x00 ],                                  /* ret 12 */
            _ => null
        };
        if (code == null) return IntPtr.Zero;
        var page = VirtualAlloc(IntPtr.Zero, 4096, 0x3000 /* MEM_COMMIT | MEM_RESERVE */, 0x04 /* PAGE_READWRITE */);
        if (page == IntPtr.Zero) return IntPtr.Zero;
        Marshal.Copy(code, 0, page, code.Length);
        uint old;
        if (VirtualProtect(page, 4096, 0x20 /* PAGE_EXECUTE_READ */, &old) == 0) return IntPtr.Zero;
        _ = FlushInstructionCache(-1, page, 4096);
        return page;
    }

    static IntPtr MakeVtbl(int extra)
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(Ccw), sizeof(IntPtr) * (6 + extra));
        FillInspectable(v);
        if (extra == 1) v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&ActivateInstance;
        return (IntPtr)v;
    }

    static IntPtr MakeInner()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(Ccw), sizeof(IntPtr) * 6);
        FillInspectable(v);
        v[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&InnerQuery;
        v[1] = nativeRefs.One != IntPtr.Zero ? nativeRefs.One : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&InnerAddRef;
        v[2] = nativeRefs.One != IntPtr.Zero ? nativeRefs.One : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&InnerRelease;
        return (IntPtr)v;
    }

    /* AddRef and Release in machine code (x64): objects are never freed in the experiment, so they only forward to the
     * outer object (through block[2]) or return 1. Native code calls them more than anything else; in machine code
     * they need no transition into the runtime. Elsewhere (and with XAMLSHIM_MANAGEDREFS=1) the managed versions. */
    [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr address, nuint size, uint type, uint protect);
    [DllImport("kernel32.dll")] static extern int VirtualProtect(IntPtr address, nuint size, uint protect, uint* old);
    [DllImport("kernel32.dll")] static extern int FlushInstructionCache(IntPtr process, IntPtr address, nuint size);

    static (IntPtr, IntPtr, IntPtr) NativeRefThunks()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || Environment.GetEnvironmentVariable("XAMLSHIM_MANAGEDREFS") == "1")
            return (IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        static byte[] Thunk(byte slot) => [
            0x48, 0x8B, 0x41, 0x10,         /* mov rax, [rcx+16]    the outer cell */
            0x48, 0x8B, 0x00,               /* mov rax, [rax]       the outer object */
            0x48, 0x85, 0xC0,               /* test rax, rax */
            0x74, 0x09,                     /* jz one */
            0x48, 0x89, 0xC1,               /* mov rcx, rax */
            0x48, 0x8B, 0x00,               /* mov rax, [rax]       its vtable */
            0xFF, 0x60, slot,               /* jmp [rax+slot]       its AddRef or Release */
            0xB8, 0x01, 0x00, 0x00, 0x00,   /* one: mov eax, 1 */
            0xC3 ];                         /* ret */
        var addRef = Thunk(0x08);
        var release = Thunk(0x10);
        var page = VirtualAlloc(IntPtr.Zero, 4096, 0x3000 /* MEM_COMMIT | MEM_RESERVE */, 0x04 /* PAGE_READWRITE */);
        if (page == IntPtr.Zero) return (IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Marshal.Copy(addRef, 0, page, addRef.Length);
        Marshal.Copy(release, 0, page + 32, release.Length);
        byte[] one = [0xB8, 0x01, 0x00, 0x00, 0x00, 0xC3];   /* mov eax, 1; ret: the inner object's and weak references' */
        Marshal.Copy(one, 0, page + 64, one.Length);
        uint old;
        if (VirtualProtect(page, 4096, 0x20 /* PAGE_EXECUTE_READ */, &old) == 0) return (IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        _ = FlushInstructionCache(-1, page, 4096);
        return (page, page + 32, page + 64);
    }

    public static void FillInspectable(IntPtr* v)
    {
        v[0] = QueryThunk;
        v[1] = nativeRefs.AddRef != IntPtr.Zero ? nativeRefs.AddRef : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRef;
        v[2] = nativeRefs.Release != IntPtr.Zero ? nativeRefs.Release : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Release;
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, Guid**, int>)&GetIids;
        v[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetRuntimeClassName;
        v[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&GetTrustLevel;
    }

    static CcwState State(IntPtr block) => (CcwState)GCHandle.FromIntPtr(((IntPtr*)block)[1]).Target!;
    public static object Target(IntPtr block) => State(block).Managed;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Query(IntPtr block, Guid* iid, IntPtr* result)
    {
        var s = State(block);
        if (s.Outer != IntPtr.Zero) return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)s.Outer)[0])(s.Outer, iid, result);
        return s.LocalQuery(*iid, result);
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int QueryFrom(IntPtr block, Guid* iid, IntPtr* result, IntPtr caller)
    {
        var s = State(block);
        /* also where an application has derived its own class from the shim's container; a container of the package itself, which is made over the
         * shim's Control, has the interface from its outer object and not from here */
        if (WinUi2.IsContainer(iid) && s.Has(*iid) && WinUi2.Foreign(*iid, caller))
        {
            *result = IntPtr.Zero;
            return unchecked((int)0x80004002);
        }
        if (s.Outer != IntPtr.Zero) return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)s.Outer)[0])(s.Outer, iid, result);
        return s.LocalQuery(*iid, result);
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint AddRef(IntPtr block)
    {
        var s = State(block);
        if (s.Outer != IntPtr.Zero) return ComAddRef(s.Outer);
        return (uint)Interlocked.Increment(ref s.Refs);
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint Release(IntPtr block)
    {
        var s = State(block);
        if (s.Outer != IntPtr.Zero) return ComRelease(s.Outer);
        return (uint)Math.Max(0, Interlocked.Decrement(ref s.Refs));   /* never freed in the experiment */
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int InnerQuery(IntPtr block, Guid* iid, IntPtr* result) => State(block).LocalQuery(*iid, result);
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint InnerAddRef(IntPtr block) => (uint)Interlocked.Increment(ref State(block).Refs);
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint InnerRelease(IntPtr block) => (uint)Math.Max(0, Interlocked.Decrement(ref State(block).Refs));
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetIids(IntPtr block, uint* count, Guid** iids) { *count = 0; *iids = null; return 0; }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetRuntimeClassName(IntPtr block, IntPtr* name)
    {
        var className = State(block).Managed.RuntimeClassName;
        if (Calls) Log($"GetRuntimeClassName {className}");
        *name = HString.Create(className);
        return 0;
    }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int GetTrustLevel(IntPtr block, int* level) { *level = 0; return 0; }
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int ActivateInstance(IntPtr block, IntPtr* result)
    {
        try { return ((ShimFactory)Target(block)).ActivateInstance(result); }
        catch (Exception e) { return Fail("ActivateInstance", e); }
    }

    // ---- managed side ----

    static CcwState StateOf(ShimObject o)
    {
        lock (o) return o.CcwData ??= new CcwState(o);
    }

    public static string Describe(ShimObject o)
    {
        var s = o.CcwData;
        if (s == null) return "no ccw";
        var vtbl = s.Outer != IntPtr.Zero ? *(IntPtr*)s.Outer : IntPtr.Zero;
        return $"outer {s.Outer:x} vtbl {vtbl:x} inner {s.Inner:x} refs {s.Refs}";
    }

    /* an AddRef'd IInspectable for o (its outer object when aggregated) */
    public static IntPtr Get(ShimObject? o)
    {
        if (o == null) return IntPtr.Zero;
        var s = StateOf(o);
        if (s.Outer != IntPtr.Zero) { ComAddRef(s.Outer); return s.Outer; }
        Interlocked.Increment(ref s.Refs);
        return s.Inspectable;
    }

    /* an AddRef'd pointer to the default interface of o: what the ABI passes for a parameter of a class type */
    public static IntPtr GetDefault(ShimObject? o)
    {
        if (o == null) return IntPtr.Zero;
        var s = StateOf(o);
        return Get(o, s.Default.Iid);
    }

    /* an AddRef'd pointer to one interface of o */
    public static IntPtr Get(ShimObject o, Guid iid)
    {
        var s = StateOf(o);
        IntPtr p;
        if (s.Outer != IntPtr.Zero) { QueryInterface(s.Outer, iid, out p); return p; }
        s.LocalQuery(iid, &p);
        return p;
    }

    /* the outer object of o is gone (the application's constructor failed after composing over it): o answers for
     * itself again */
    public static void Detach(ShimObject o)
    {
        var s = o.CcwData;
        if (s == null || s.Outer == IntPtr.Zero) return;
        Log($"detached {o.RuntimeClassName} from its destroyed outer {s.Outer:x}");
        s.Outer = IntPtr.Zero;
    }

    /* composable activation: the new object o is the inner of outer (may be null); returns (inner, instance) */
    public static (IntPtr Inner, IntPtr Instance) Compose(ShimObject o, IntPtr outer)
    {
        var s = StateOf(o);
        if (outer == IntPtr.Zero) return (IntPtr.Zero, Get(o));
        s.Outer = outer;                                  /* not AddRef'd: the outer owns the inner */
        var inner = (IntPtr*)NativeMemory.Alloc(24);
        inner[0] = innerVtbl;
        inner[1] = GCHandle.ToIntPtr(s.Handle);
        inner[2] = (IntPtr)s.OuterCell;
        s.Inner = (IntPtr)inner;
        s.Refs = 1;
        var instance = s.Identity;
        ComAddRef(outer);
        return ((IntPtr)inner, instance);
    }

    /* one of our own blocks: an application's object that gives it for an interface has not got that interface itself */
    public static bool IsOwnBlock(IntPtr p) => p != IntPtr.Zero && (*(IntPtr**)p)[0] == QueryThunk;

    /* the shim object behind a native pointer: one of our blocks, or an outer object that aggregates one */
    public static ShimObject? Unwrap(IntPtr p)
    {
        if (p == IntPtr.Zero) return null;
        if ((*(IntPtr**)p)[0] == QueryThunk) return State(p).Managed;
        if (QueryInterface(p, IID_IShimObject, out var block) < 0) return null;
        /* an object that answers every interface (Wine's logging stubs) hands back itself: only the shim's own block */
        if ((*(IntPtr**)block)[0] != QueryThunk) { ComRelease(block); return null; }
        var o = State(block).Managed;
        ComRelease(block);
        return o;
    }

    /* the shim wrapping a framework (Uno) object, made once per object */
    public static T Wrap<T>(object uno, Func<T> make) where T : ShimObject => (T)wrappers.GetValue(uno, _ => make());
    public static ShimObject? Wrapped(object uno) => wrappers.TryGetValue(uno, out var w) ? w : null;

    public static int QueryInterface(IntPtr p, Guid iid, out IntPtr result)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)p)[0])(p, &iid, &r);
        result = r;
        return hr;
    }
    public static uint ComAddRef(IntPtr p) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)p)[1])(p);
    public static uint ComRelease(IntPtr p) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)p)[2])(p);
}

/* Windows.UI.Xaml.Interop.TypeName: HSTRING Name, TypeKind Kind (Primitive 0, Metadata 1, Custom 2) */
[StructLayout(LayoutKind.Sequential)]
public struct TypeName
{
    public IntPtr Name;
    public int Kind;
}

public static unsafe class HString
{
    [DllImport("combase.dll")] static extern int WindowsCreateString(char* s, uint length, IntPtr* result);
    [DllImport("combase.dll")] static extern char* WindowsGetStringRawBuffer(IntPtr s, uint* length);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr s);

    public static IntPtr Create(string s)
    {
        IntPtr h;
        int hr;
        fixed (char* p = s) hr = WindowsCreateString(p, (uint)s.Length, &h);
        Marshal.ThrowExceptionForHR(hr);
        return h;
    }
    public static string Read(IntPtr h)
    {
        if (h == IntPtr.Zero) return "";
        uint length;
        var p = WindowsGetStringRawBuffer(h, &length);
        return new string(p, 0, (int)length);
    }
    public static void Delete(IntPtr h) { if (h != IntPtr.Zero) Marshal.ThrowExceptionForHR(WindowsDeleteString(h)); }
}
