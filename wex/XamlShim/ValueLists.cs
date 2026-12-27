// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Lists whose elements are values: PointCollection (IVector<Point>) and DoubleCollection (IVector<Double>), over Uno's. The elements
// lie in the caller's memory as they are; the methods that take one by value have an entry for each type, because a point and
// a number come in different registers. The rest is the same code for both.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Mux = Microsoft.UI.Xaml;

namespace XamlShim.Abi;

/* a list of values, read and written through memory */
unsafe abstract class ValueList
{
    public abstract int Count { get; }
    public abstract string Signature { get; }                /* of the element, for the IIDs */
    public abstract string ElementName { get; }
    public abstract int Size { get; }                        /* of the element, in bytes */
    public abstract void Read(int index, void* to);
    public abstract void Set(int index, void* from);
    public abstract void Insert(int index, void* from);
    public abstract int IndexOf(void* item);
    public abstract void RemoveAt(int index);
    public abstract void Clear();

    public uint Many(int start, uint capacity, byte* items)
    {
        uint n = 0;
        for (int i = start; i >= 0 && i < Count && n < capacity; i++, n++) Read(i, items + n * Size);
        return n;
    }
}

sealed unsafe class PointValues(IList<Windows.Foundation.Point> list) : ValueList
{
    static Windows.Foundation.Point From(void* p) => new(((Foundation_Point*)p)->X, ((Foundation_Point*)p)->Y);
    public override int Count => list.Count;
    public override string Signature => "struct(Windows.Foundation.Point;f4;f4)";
    public override string ElementName => "Windows.Foundation.Point";
    public override int Size => sizeof(Foundation_Point);
    public override void Read(int index, void* to) { var p = list[index]; *(Foundation_Point*)to = new() { X = (float)p.X, Y = (float)p.Y }; }
    public override void Set(int index, void* from) => list[index] = From(from);
    public override void Insert(int index, void* from) => list.Insert(index, From(from));
    public override int IndexOf(void* item) => list.IndexOf(From(item));
    public override void RemoveAt(int index) => list.RemoveAt(index);
    public override void Clear() => list.Clear();
}

sealed unsafe class DoubleValues(IList<double> list) : ValueList
{
    public override int Count => list.Count;
    public override string Signature => "f8";
    public override string ElementName => "Double";
    public override int Size => sizeof(double);
    public override void Read(int index, void* to) => *(double*)to = list[index];
    public override void Set(int index, void* from) => list[index] = *(double*)from;
    public override void Insert(int index, void* from) => list.Insert(index, *(double*)from);
    public override int IndexOf(void* item) => list.IndexOf(*(double*)item);
    public override void RemoveAt(int index) => list.RemoveAt(index);
    public override void Clear() => list.Clear();
}

/* a shim whose methods below work on a list of values */
interface IValueListOwner { ValueList Values { get; } }

/* the read-only view of a list of values, and an iterator over one */
sealed unsafe class ValueListReader(ValueList values, bool iterator) : ShimObject, IValueListOwner
{
    public ValueList Values => values;
    public int Index;
    public override string RuntimeClassName => $"Windows.Foundation.Collections.{(iterator ? "IIterator" : "IVectorView")}`1<{values.ElementName}>";
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces { get; } =
        iterator ? ValueListAbi.Iterator(values) : ValueListAbi.View(values);
}

static unsafe class ValueListAbi
{
    static Guid Iid(string of, ValueList values) => PInterface.Iid($"pinterface({{{of}}};{values.Signature})");
    static (Guid, IntPtr, Func<object, bool>) Iterable(ValueList values) => (Iid("faa585ea-6214-4217-afda-7f46de5869b3", values), IterableVtbl, _ => true);
    /* the default interface first */
    public static (Guid, IntPtr, Func<object, bool>)[] Vector(ValueList values) =>
        [(Iid("913337e9-11a1-4345-a3a2-4e7f956e222d", values), values is PointValues ? PointVtbl : DoubleVtbl, _ => true), Iterable(values)];
    public static (Guid, IntPtr, Func<object, bool>)[] View(ValueList values) =>
        [(Iid("bbe1fa4c-b0e3-4583-baef-1f1b2e483e56", values), values is PointValues ? PointViewVtbl : DoubleViewVtbl, _ => true), Iterable(values)];
    public static (Guid, IntPtr, Func<object, bool>)[] Iterator(ValueList values) => [(Iid("6a79e863-4300-459a-9966-cbb660963ee1", values), IteratorVtbl, _ => true)];

    static readonly IntPtr PointVtbl = MakeVector(true), DoubleVtbl = MakeVector(false), PointViewVtbl = MakeView(true), DoubleViewVtbl = MakeView(false),
                           IterableVtbl = MakeIterable(), IteratorVtbl = MakeIterator();

    static IntPtr* Table(int slots)
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(ValueListAbi), sizeof(IntPtr) * slots);
        Ccw.FillInspectable(v);
        return v;
    }

    static IntPtr MakeVector(bool point)
    {
        var v = Table(18);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, void*, int>)&GetAt;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetSize;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&GetView;
        v[9] = IndexOf(point);
        v[10] = point ? (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, Foundation_Point, int>)&SetPoint : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, double, int>)&SetDouble;
        v[11] = point ? (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, Foundation_Point, int>)&InsertPoint : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, double, int>)&InsertDouble;
        v[12] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, int>)&RemoveAt;
        v[13] = point ? (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Foundation_Point, int>)&AppendPoint : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, double, int>)&AppendDouble;
        v[14] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&RemoveAtEnd;
        v[15] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Clear;
        v[16] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, byte*, uint*, int>)&GetMany;
        v[17] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, int>)&ReplaceAll;
        return (IntPtr)v;
    }

    static IntPtr MakeView(bool point)
    {
        var v = Table(10);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, void*, int>)&GetAt;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)&GetSize;
        v[8] = IndexOf(point);
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, byte*, uint*, int>)&GetMany;
        return (IntPtr)v;
    }

    static IntPtr IndexOf(bool point) => point ? (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Foundation_Point, uint*, byte*, int>)&IndexOfPoint
                                               : (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, double, uint*, byte*, int>)&IndexOfDouble;

    static IntPtr MakeIterable()
    {
        var v = Table(7);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&First;
        return (IntPtr)v;
    }

    static IntPtr MakeIterator()
    {
        var v = Table(10);
        v[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, void*, int>)&GetCurrent;
        v[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&GetHasCurrent;
        v[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)&MoveNext;
        v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, uint*, int>)&GetManyNext;
        return (IntPtr)v;
    }

    static ValueList Of(IntPtr block) => ((IValueListOwner)Ccw.Target(block)).Values;
    static int Set(IntPtr b, uint index, void* item) => VectorShim.Run("IVector.SetAt", () => { Of(b).Set((int)index, item); return 0; });
    static int Insert(IntPtr b, uint index, void* item) => VectorShim.Run("IVector.InsertAt", () => { Of(b).Insert((int)index, item); return 0; });
    static int Append(IntPtr b, void* item) => VectorShim.Run("IVector.Append", () => { var l = Of(b); l.Insert(l.Count, item); return 0; });
    static int Find(IntPtr b, void* item, uint* index, byte* found) => VectorShim.Run("IVector.IndexOf", () =>
    {
        int i = Of(b).IndexOf(item);
        *found = (byte)(i >= 0 ? 1 : 0);
        *index = (uint)Math.Max(i, 0);
        return 0;
    });

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int SetPoint(IntPtr b, uint index, Foundation_Point item) => Set(b, index, &item);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int SetDouble(IntPtr b, uint index, double item) => Set(b, index, &item);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int InsertPoint(IntPtr b, uint index, Foundation_Point item) => Insert(b, index, &item);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int InsertDouble(IntPtr b, uint index, double item) => Insert(b, index, &item);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int AppendPoint(IntPtr b, Foundation_Point item) => Append(b, &item);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int AppendDouble(IntPtr b, double item) => Append(b, &item);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int IndexOfPoint(IntPtr b, Foundation_Point item, uint* index, byte* found) => Find(b, &item, index, found);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])] static int IndexOfDouble(IntPtr b, double item, uint* index, byte* found) => Find(b, &item, index, found);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetAt(IntPtr b, uint index, void* item) => VectorShim.Run("IVector.GetAt", () => { Of(b).Read((int)index, item); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetSize(IntPtr b, uint* size) => VectorShim.Run("IVector.get_Size", () => { *size = (uint)Of(b).Count; return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetView(IntPtr b, IntPtr* view) => VectorShim.Run("IVector.GetView", () => { *view = Ccw.GetDefault(new ValueListReader(Of(b), false)); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int RemoveAt(IntPtr b, uint index) => VectorShim.Run("IVector.RemoveAt", () => { Of(b).RemoveAt((int)index); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int RemoveAtEnd(IntPtr b) => VectorShim.Run("IVector.RemoveAtEnd", () => { var l = Of(b); l.RemoveAt(l.Count - 1); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Clear(IntPtr b) => VectorShim.Run("IVector.Clear", () => { Of(b).Clear(); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMany(IntPtr b, uint start, uint capacity, byte* items, uint* actual) => VectorShim.Run("IVector.GetMany", () => { *actual = Of(b).Many((int)start, capacity, items); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ReplaceAll(IntPtr b, uint count, byte* items) => VectorShim.Run("IVector.ReplaceAll", () =>
    {
        var l = Of(b);
        l.Clear();
        for (int i = 0; i < count; i++) l.Insert(i, items + i * l.Size);
        return 0;
    });

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int First(IntPtr b, IntPtr* iterator) => VectorShim.Run("IIterable.First", () => { *iterator = Ccw.GetDefault(new ValueListReader(Of(b), true)); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCurrent(IntPtr b, void* item) => VectorShim.Run("IIterator.get_Current", () => { var r = (ValueListReader)Ccw.Target(b); r.Values.Read(r.Index, item); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetHasCurrent(IntPtr b, byte* has) => VectorShim.Run("IIterator.get_HasCurrent", () => { var r = (ValueListReader)Ccw.Target(b); *has = (byte)(r.Index < r.Values.Count ? 1 : 0); return 0; });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int MoveNext(IntPtr b, byte* has) => VectorShim.Run("IIterator.MoveNext", () =>
    {
        var r = (ValueListReader)Ccw.Target(b);
        if (r.Index < r.Values.Count) r.Index++;
        *has = (byte)(r.Index < r.Values.Count ? 1 : 0);
        return 0;
    });
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetManyNext(IntPtr b, uint capacity, byte* items, uint* actual) => VectorShim.Run("IIterator.GetMany", () =>
    {
        var r = (ValueListReader)Ccw.Target(b);
        *actual = r.Values.Many(r.Index, capacity, items);
        r.Index += (int)*actual;
        return 0;
    });
}

public partial class UI_Xaml_Media_PointCollection : IValueListOwner
{
    ValueList? values;
    ValueList IValueListOwner.Values => values ??= new PointValues((Mux.Media.PointCollection)UnoObject!);
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => ValueListAbi.Vector(((IValueListOwner)this).Values);
}

public partial class UI_Xaml_Media_DoubleCollection : IValueListOwner
{
    ValueList? values;
    ValueList IValueListOwner.Values => values ??= new DoubleValues((Mux.Media.DoubleCollection)UnoObject!);
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => ValueListAbi.Vector(((IValueListOwner)this).Values);
}
