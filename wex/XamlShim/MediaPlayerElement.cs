// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// Windows.UI.Xaml.Controls.MediaPlayerElement over Uno's. The player and the source are the system's objects
// (Windows.Media.Playback), which Uno's element cannot take: they are kept here and given back as they are. The element
// shows its transport controls, which follow the player (NativePlayer), and the pictures of a video (NativePicture). The same for the
// MediaPlayerPresenter, the part of the element's template for the picture.
namespace XamlShim.Abi;

public unsafe partial class UI_Xaml_Controls_MediaPlayerElement
{
    static readonly Guid IID_IMediaPlayer = new("381a83cb-6fff-499b-8d64-2885dfc1249e");
    static readonly Guid IID_IMediaPlayerSource2 = new("82449b9f-7322-4c0b-b03b-3e69a48260c5");
    static readonly Guid IID_IMediaPlaybackSource = new("ef9dc2bc-9317-4696-b051-2bad643177b5");

    /* before Uno makes a presenter */
    static UI_Xaml_Controls_MediaPlayerElement() => NativePlayer.Register();

    object? player, source;     /* NativeObject, which holds the reference */
    NativePlayer? link;

    int IUI_Xaml_Controls_IMediaPlayerElement_Abi.get_MediaPlayer(IntPtr* result)
    {
        *result = Boxing.BoxAs(player, IID_IMediaPlayer);
        return 0;
    }

    int IUI_Xaml_Controls_IMediaPlayerElement_Abi.SetMediaPlayer(IntPtr mediaPlayer)
    {
        var given = Boxing.Unbox(mediaPlayer);
        if (!Equals(given, player))
        {
            player = given;
            if (UnoObject is Microsoft.UI.Xaml.Controls.MediaPlayerElement element) link = NativePlayer.Connect(element, given, link);
        }
        return source == null ? 0 : Pass();
    }

    int IUI_Xaml_Controls_IMediaPlayerElement_Abi.get_Source(IntPtr* result)
    {
        *result = Boxing.BoxAs(source, IID_IMediaPlaybackSource);
        return 0;
    }

    int IUI_Xaml_Controls_IMediaPlayerElement_Abi.put_Source(IntPtr value)
    {
        source = Boxing.Unbox(value);
        return Pass();
    }

    /* IMediaPlayerSource2.put_Source of the player */
    int Pass()
    {
        if (player == null)
        {
            /* Windows makes a player of its own here; not done yet (BXAML-125) */
            if (source != null) Ccw.Log("MediaPlayerElement.Source without SetMediaPlayer: kept, nothing plays");
            return 0;
        }
        var target = Boxing.BoxAs(player, IID_IMediaPlayerSource2);
        if (target == IntPtr.Zero) return 0;
        var given = Boxing.BoxAs(source, IID_IMediaPlaybackSource);
        try { return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)target)[7])(target, given); }
        finally
        {
            if (given != IntPtr.Zero) Ccw.ComRelease(given);
            Ccw.ComRelease(target);
        }
    }
}

public unsafe partial class UI_Xaml_Controls_MediaPlayerPresenter
{
    object? player;

    int IUI_Xaml_Controls_IMediaPlayerPresenter_Abi.get_MediaPlayer(IntPtr* result)
    {
        *result = Boxing.BoxAs(player, new Guid("381a83cb-6fff-499b-8d64-2885dfc1249e"));
        return 0;
    }

    int IUI_Xaml_Controls_IMediaPlayerPresenter_Abi.put_MediaPlayer(IntPtr value)
    {
        player = Boxing.Unbox(value);
        if (player != null) Ccw.Log("MediaPlayerPresenter.MediaPlayer: kept, no picture");   /* BXAML-125 */
        return 0;
    }
}
