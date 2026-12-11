// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// A stand-in for Windows.UI.Xaml.Controls.MediaElement, which Uno does not have (WinUI 3 dropped it for
// MediaPlayerElement): an application's compiled XAML that names one loads (Snipping Tool's overlay has a collapsed one
// for its shutter sound), and its code's casts and calls succeed. Nothing is played; properties keep their values. The
// XAML reader finds it by its CLR name (XbfLoader.StandInControls), the generated shim class serves it. The first one
// made logs a FIXME.
namespace Microsoft.UI.Xaml.Controls;

public class MediaElement : FrameworkElement
{
    static int made;

    public MediaElement()
    {
        if (Interlocked.Exchange(ref made, 1) == 0)
            XamlShim.Abi.Ccw.Log("FIXME: Windows.UI.Xaml.Controls.MediaElement is a stand-in that plays nothing");
    }

    public Uri? Source { get; set; }
    public bool AutoPlay { get; set; } = true;
    public bool IsMuted { get; set; }
    public bool IsLooping { get; set; }
    public double Volume { get; set; } = 0.5;
    public double Balance { get; set; }
    public double PlaybackRate { get; set; } = 1;
    public double DefaultPlaybackRate { get; set; } = 1;
    public Media.Stretch Stretch { get; set; } = Media.Stretch.Uniform;
    public bool AreTransportControlsEnabled { get; set; }
    public bool IsFullWindow { get; set; }
    public bool RealTimePlayback { get; set; }
}
