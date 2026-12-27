// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The compositor of system XAML is a DirectComposition device as well, the same object: it answers for IDCompositionDevice (a
// Compositor that a program makes itself does not; both measured on Windows 11). The Microsoft Store asks for it in the middle of
// going to another page, and without it that ends half way. The shim's compositor is always that of XAML.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XamlShim.Abi;

public unsafe partial class UI_Composition_Compositor
{
    internal static readonly Guid IID_IDCompositionDevice = new("c37ea93a-e7aa-450d-b16f-9746cb0407f3");

    static readonly (Guid, IntPtr, Func<object, bool>)[] device = [(IID_IDCompositionDevice, MakeDevice(), _ => true)];
    internal override (Guid Iid, IntPtr Vtbl, Func<object, bool> Implements)[]? CustomInterfaces => device;

    [StructLayout(LayoutKind.Sequential)]
    internal struct FrameStatistics   /* DCOMPOSITION_FRAME_STATISTICS */
    {
        public long LastFrameTime;
        public uint RateNumerator, RateDenominator;
        public long CurrentTime, TimeFrequency, NextEstimatedFrameTime;
    }

    static IntPtr MakeDevice()
    {
        var v = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(UI_Composition_Compositor), sizeof(IntPtr) * 27);
        var inspectable = stackalloc IntPtr[6];
        Ccw.FillInspectable(inspectable);
        for (int i = 0; i < 3; ++i) v[i] = inspectable[i];
        v[3] = v[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int>)&Commit;   /* Commit, WaitForCommitCompletion */
        v[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, FrameStatistics*, int>)&GetFrameStatistics;
        /* what makes objects of DirectComposition; the number of arguments counts on x86 */
        var one = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)&Create1;
        for (int i = 6; i < 26; ++i) v[i] = one;
        v[6] = v[17] = v[22] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)&Create3;   /* TargetForHwnd, the two groups of transforms */
        v[8] = v[9] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int, int, IntPtr*, int>)&Create5;       /* Surface, VirtualSurface */
        v[10] = v[11] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)&Create2;                   /* SurfaceFromHandle, SurfaceFromHwnd */
        v[26] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int*, int>)&CheckDeviceState;
        return (IntPtr)v;
    }

    /* Uno's visuals take each change at once and the next frame shows it, so there is nothing to hand over. Waiting for that
     * frame here would never end: the thread that asks is the one that draws. */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Commit(IntPtr block) => 0;

    /* 60 frames per second, the pace of Uno's own timer, from now on */
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetFrameStatistics(IntPtr block, FrameStatistics* statistics)
    {
        long now = Stopwatch.GetTimestamp();
        *statistics = new FrameStatistics
        {
            LastFrameTime = now, CurrentTime = now, RateNumerator = 60, RateDenominator = 1,
            TimeFrequency = Stopwatch.Frequency, NextEstimatedFrameTime = now + Stopwatch.Frequency / 60,
        };
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int CheckDeviceState(IntPtr block, int* valid) { *valid = 1; return 0; }

    static int None(IntPtr* result)
    {
        Ccw.NotImplemented("an object of IDCompositionDevice");
        *result = IntPtr.Zero;
        return unchecked((int)0x80004001);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Create1(IntPtr block, IntPtr* result) => None(result);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Create2(IntPtr block, IntPtr a, IntPtr* result) => None(result);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Create3(IntPtr block, IntPtr a, IntPtr b, IntPtr* result) => None(result);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Create5(IntPtr block, uint a, uint b, int c, int d, IntPtr* result) => None(result);
}
