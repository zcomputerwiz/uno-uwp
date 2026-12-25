// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The pictures of a video in Uno's MediaPlayerPresenter, the part of a MediaPlayerElement's template that shows them. Uno asks an extension for
// that (IMediaPlayerPresenterExtension), which puts an element into the presenter: here an Image with a bitmap of the video's own size, scaled as
// the presenter's Stretch says. A timer of the presenter's thread asks the system's player for a new picture (NativePlayer.CopyFrame), often
// while it plays and now and then while it does not, since a seek has a new one, too. A sound file has no pictures and no timer.
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Imaging = Microsoft.UI.Xaml.Media.Imaging;
using MuxControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

sealed unsafe class NativePicture : MuxControls.IMediaPlayerPresenterExtension
{
    static readonly PropertyInfo? child = typeof(MuxControls.MediaPlayerPresenter).GetProperty("Child", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    /* what this file needs of Uno's own members, for the self-test */
    internal static bool HasMembers => child?.CanWrite == true;

    readonly MuxControls.MediaPlayerPresenter presenter;
    readonly MuxControls.Image image = new();
    Microsoft.UI.Xaml.DispatcherTimer? timer;
    NativePlayer? link;
    Imaging.WriteableBitmap? bitmap;
    byte[] pixels = [];
    long time;
    bool failed;

    public NativePicture(MuxControls.MediaPlayerPresenter presenter)
    {
        this.presenter = presenter;
        image.Stretch = presenter.Stretch;
        child?.SetValue(presenter, image);
        presenter.Loaded += (_, _) => Update();
        presenter.Unloaded += (_, _) => timer?.Stop();
    }

    public uint NaturalVideoWidth => link?.VideoWidth ?? 0;
    public uint NaturalVideoHeight => link?.VideoHeight ?? 0;
    public void StretchChanged() => image.Stretch = presenter.Stretch;

    public void MediaPlayerChanged()
    {
        if (link != null) link.VideoChanged -= Update;
        link = NativePlayer.Of(presenter.MediaPlayer);
        if (link != null) link.VideoChanged += Update;
        Update();
    }

    /* another player, another size, or the presenter came onto a page */
    void Update()
    {
        time = 0;
        failed = false;
        if (NaturalVideoWidth == 0 || NaturalVideoHeight == 0)
        {
            timer?.Stop();
            image.Source = bitmap = null;
            return;
        }
        if (!presenter.IsLoaded) return;
        if (timer == null)
        {
            timer = new();
            timer.Tick += (_, _) => Tick();
        }
        timer.Interval = TimeSpan.FromMilliseconds(10);
        timer.Start();
    }

    void Tick()
    {
        var interval = TimeSpan.FromMilliseconds(link?.IsPlaying == true ? 10 : 100);
        if (timer!.Interval != interval) timer.Interval = interval;
        Look();
    }

    /* whether there was a new picture */
    internal bool Look()
    {
        int w = (int)NaturalVideoWidth, h = (int)NaturalVideoHeight;
        if (link == null || failed || w == 0 || h == 0) return false;
        if (pixels.Length != w * h * 4) pixels = new byte[w * h * 4];
        int hr;
        fixed (byte* p = pixels) fixed (long* t = &time) hr = link.CopyFrame(p, w * 4, w, h, t);
        if (hr < 0)
        {
            /* the size is just changing: Update comes */
            if (hr != unchecked((int)0x80070057)) { failed = true; Ccw.Log($"pictures of a video {w}x{h}: {hr:x8}"); }
            return false;
        }
        if (hr != 0) return false;
        /* the fourth byte is not said to be anything */
        var span = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
        var blocks = MemoryMarshal.Cast<uint, Vector<uint>>(span);
        var opaque = new Vector<uint>(0xff000000);
        for (int i = 0; i < blocks.Length; i++) blocks[i] |= opaque;
        for (int i = blocks.Length * Vector<uint>.Count; i < span.Length; i++) span[i] |= 0xff000000;
        bool replaced = bitmap == null || bitmap.PixelWidth != w || bitmap.PixelHeight != h;
        if (replaced) bitmap = new(w, h);
        using (var target = bitmap!.PixelBuffer.AsStream()) target.Write(pixels, 0, pixels.Length);
        bitmap.Invalidate();
        if (replaced)
        {
            image.Source = bitmap;
            Ccw.Log($"pictures of a video {w}x{h}: the first at {time / 10000} ms");
        }
        return true;
    }

    /* Uno's element does these itself */
    public void RequestFullScreen() { }
    public void ExitFullScreen() { }
    public void RequestCompactOverlay() { }
    public void ExitCompactOverlay() { }
}
