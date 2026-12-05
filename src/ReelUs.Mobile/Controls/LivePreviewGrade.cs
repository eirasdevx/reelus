namespace ReelUs.Mobile.Controls;

/// <summary>
/// Applies the recipe's colour matrix to the native camera preview, live, without touching frames
/// (no pixels are read or copied). Android only: CameraX's PreviewView is switched to
/// TextureView ("compatible") mode and composited through a hardware layer with a
/// ColorMatrixColorFilter. Other platforms return false and fall back to the overlay.
/// </summary>
public static class LivePreviewGrade
{
    /// <summary>Whether this platform can grade the preview exactly.</summary>
    public static bool IsSupported =>
#if ANDROID
        true;
#else
        false;
#endif

    /// <summary>Call when the camera handler connects, before the preview starts.</summary>
    public static void Prepare(IViewHandler? handler)
    {
#if ANDROID
        if (handler?.PlatformView is AndroidX.Camera.View.PreviewView preview)
        {
            // SurfaceView (performance mode) bypasses the view hierarchy, so a layer filter
            // would not reach it. TextureView is composited like any other view.
            preview.SetImplementationMode(AndroidX.Camera.View.PreviewView.ImplementationMode.Compatible!);
        }
#endif
    }

    /// <summary>
    /// Applies a 4x5 row-major matrix whose translation column is in 0..1 (Skia layout).
    /// A null matrix removes the filter.
    /// </summary>
    public static bool Apply(IViewHandler? handler, float[]? matrix4x5)
    {
#if ANDROID
        if (handler?.PlatformView is not AndroidX.Camera.View.PreviewView preview)
        {
            return false;
        }

        if (matrix4x5 is null || matrix4x5.Length != 20)
        {
            preview.SetLayerType(Android.Views.LayerType.None, null);
            return true;
        }

        // Android expects the translation column in 0..255.
        var m = (float[])matrix4x5.Clone();
        for (int row = 0; row < 4; row++)
        {
            m[row * 5 + 4] *= 255f;
        }

        using var colorMatrix = new Android.Graphics.ColorMatrix(m);
        using var paint = new Android.Graphics.Paint();
        paint.SetColorFilter(new Android.Graphics.ColorMatrixColorFilter(colorMatrix));
        preview.SetLayerType(Android.Views.LayerType.Hardware, paint);
        return true;
#else
        _ = handler;
        _ = matrix4x5;
        return false;
#endif
    }
}
