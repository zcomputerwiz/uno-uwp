// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Controls.MediaElement over the silent stand-in (MediaElement.cs): properties keep their values,
// Play, Pause, Stop and SetSource succeed without playing, the state stays Closed, and event handlers are accepted and
// never raised. Source is the application's own Uri object, handed back as it is.
using System.Runtime.InteropServices;
using Stand = Microsoft.UI.Xaml.Controls.MediaElement;

namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Controls_MediaElement
{
    Stand Media => (Stand)UnoObject!;
    IntPtr source;
    int audioCategory, audioDeviceType;

    int IUI_Xaml_Controls_IMediaElement_Abi.get_Source(IntPtr* result)
    {
        if (source != IntPtr.Zero) Marshal.AddRef(source);
        *result = source;
        return 0;
    }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_Source(IntPtr value)
    {
        if (value != IntPtr.Zero) Marshal.AddRef(value);
        var old = Interlocked.Exchange(ref source, value);
        if (old != IntPtr.Zero) Marshal.Release(old);
        return 0;
    }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_IsMuted(byte* result) { *result = (byte)(Media.IsMuted ? 1 : 0); return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_IsMuted(byte value) { Media.IsMuted = value != 0; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_AutoPlay(byte* result) { *result = (byte)(Media.AutoPlay ? 1 : 0); return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_AutoPlay(byte value) { Media.AutoPlay = value != 0; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_Volume(double* result) { *result = Media.Volume; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_Volume(double value) { Media.Volume = value; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_Balance(double* result) { *result = Media.Balance; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_Balance(double value) { Media.Balance = value; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_IsLooping(byte* result) { *result = (byte)(Media.IsLooping ? 1 : 0); return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_IsLooping(byte value) { Media.IsLooping = value != 0; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_PlaybackRate(double* result) { *result = Media.PlaybackRate; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_PlaybackRate(double value) { Media.PlaybackRate = value; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_DefaultPlaybackRate(double* result) { *result = Media.DefaultPlaybackRate; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_DefaultPlaybackRate(double value) { Media.DefaultPlaybackRate = value; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_RealTimePlayback(byte* result) { *result = (byte)(Media.RealTimePlayback ? 1 : 0); return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_RealTimePlayback(byte value) { Media.RealTimePlayback = value != 0; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_AudioCategory(int* result) { *result = audioCategory; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_AudioCategory(int value) { audioCategory = value; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_AudioDeviceType(int* result) { *result = audioDeviceType; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_AudioDeviceType(int value) { audioDeviceType = value; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_IsAudioOnly(byte* result) { *result = 1; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_Position(long* result) { *result = 0; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.put_Position(long value) => 0;
    int IUI_Xaml_Controls_IMediaElement_Abi.get_CurrentState(int* result) { *result = 0; return 0; }   /* Closed */
    int IUI_Xaml_Controls_IMediaElement_Abi.get_CanSeek(byte* result) { *result = 0; return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.get_CanPause(byte* result) { *result = 0; return 0; }

    int IUI_Xaml_Controls_IMediaElement_Abi.Play() => 0;
    int IUI_Xaml_Controls_IMediaElement_Abi.Pause() => 0;
    int IUI_Xaml_Controls_IMediaElement_Abi.Stop() => 0;
    int IUI_Xaml_Controls_IMediaElement_Abi.SetSource(IntPtr stream, IntPtr mimeType) => 0;

    /* events: accepted, never raised */
    static int Token(long* result) { *result = Shim.Token(); return 0; }
    int IUI_Xaml_Controls_IMediaElement_Abi.add_MediaOpened(IntPtr handler, long* result) => Token(result);
    int IUI_Xaml_Controls_IMediaElement_Abi.remove_MediaOpened(long token) => 0;
    int IUI_Xaml_Controls_IMediaElement_Abi.add_MediaEnded(IntPtr handler, long* result) => Token(result);
    int IUI_Xaml_Controls_IMediaElement_Abi.remove_MediaEnded(long token) => 0;
    int IUI_Xaml_Controls_IMediaElement_Abi.add_MediaFailed(IntPtr handler, long* result) => Token(result);
    int IUI_Xaml_Controls_IMediaElement_Abi.remove_MediaFailed(long token) => 0;
    int IUI_Xaml_Controls_IMediaElement_Abi.add_CurrentStateChanged(IntPtr handler, long* result) => Token(result);
    int IUI_Xaml_Controls_IMediaElement_Abi.remove_CurrentStateChanged(long token) => 0;
}
