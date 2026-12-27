// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// A picture class of the application's own over BitmapSource, which gives itself a stream (SetSource, SetSourceAsync; StreamPictures.cs). Uno opens only
// the pictures of its two sealed classes: what stands under the application's class opens its stream as Uno's BitmapImage does.
using System.Reflection;
using Uno.UI.Xaml.Media;
using Imaging = Microsoft.UI.Xaml.Media.Imaging;

namespace XamlShim.Abi;

public class BitmapSourceStandIn : Imaging.BitmapSource
{
    static readonly MethodInfo open = typeof(Microsoft.UI.Xaml.Media.ImageSource).GetMethod("TryOpenSourceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public BitmapSourceStandIn() { }

    /* where it is shown it is opened again */
    private protected override void OnSetSource() => InvalidateSource();

    private protected override bool TryOpenSourceAsync(CancellationToken ct, int? targetWidth, int? targetHeight, out Task<ImageData>? asyncImage)
    {
        asyncImage = null;
        if (_stream == null) return false;
        var picture = new Imaging.BitmapImage();
        picture.SetSource(_stream.CloneStream());
        var arguments = new object?[] { ct, targetWidth, targetHeight, null };
        if (open.Invoke(picture, arguments) is not true) return false;
        asyncImage = (Task<ImageData>)arguments[3]!;
        return true;
    }
}
