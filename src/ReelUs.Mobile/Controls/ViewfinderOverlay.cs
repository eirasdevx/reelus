using ReelUs.Core.Imaging;

namespace ReelUs.Mobile.Controls;

/// <summary>
/// Draws over the live preview what a colour filter cannot do, with the same geometry as the
/// final pipeline (<see cref="RecipeLook"/>): light leak, vignette and the printed date.
/// Grain is deliberately NOT drawn: real film grain is finer than a screen pixel at preview
/// size, so any viewfinder imitation is just fake specks. It is in the developed photo.
/// Where the preview cannot be colour-graded natively, it also lays a light tone wash so the
/// chosen film is at least hinted at.
/// </summary>
public sealed class ViewfinderOverlay : GraphicsView
{
    public static readonly BindableProperty VignetteProperty =
        BindableProperty.Create(nameof(Vignette), typeof(float), typeof(ViewfinderOverlay), 0f, propertyChanged: Redraw);

    public static readonly BindableProperty LightLeakProperty =
        BindableProperty.Create(nameof(LightLeak), typeof(float), typeof(ViewfinderOverlay), 0f, propertyChanged: Redraw);

    public static readonly BindableProperty DateStampProperty =
        BindableProperty.Create(nameof(DateStamp), typeof(string), typeof(ViewfinderOverlay), null, propertyChanged: Redraw);

    public static readonly BindableProperty ToneProperty =
        BindableProperty.Create(nameof(Tone), typeof(Color), typeof(ViewfinderOverlay), null, propertyChanged: Redraw);

    public ViewfinderOverlay()
    {
        InputTransparent = true;
        BackgroundColor = Colors.Transparent;
        Drawable = new OverlayDrawable(this);
    }

    public float Vignette
    {
        get => (float)GetValue(VignetteProperty);
        set => SetValue(VignetteProperty, value);
    }

    public float LightLeak
    {
        get => (float)GetValue(LightLeakProperty);
        set => SetValue(LightLeakProperty, value);
    }

    /// <summary>Date text to print, or null for films without a date stamp.</summary>
    public string? DateStamp
    {
        get => (string?)GetValue(DateStampProperty);
        set => SetValue(DateStampProperty, value);
    }

    /// <summary>Optional translucent wash (fallback when the preview cannot be graded).</summary>
    public Color? Tone
    {
        get => (Color?)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    private static void Redraw(BindableObject bindable, object oldValue, object newValue) =>
        ((ViewfinderOverlay)bindable).Invalidate();

    private sealed class OverlayDrawable(ViewfinderOverlay owner) : IDrawable
    {
        public void Draw(ICanvas canvas, RectF rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            if (owner.Tone is { } tone && tone.Alpha > 0)
            {
                canvas.FillColor = tone;
                canvas.FillRectangle(rect);
            }

            DrawLightLeak(canvas, rect, owner.LightLeak);
            DrawVignette(canvas, rect, owner.Vignette);
            DrawDateStamp(canvas, rect, owner.DateStamp);
        }

        private static void DrawLightLeak(ICanvas canvas, RectF rect, float strength)
        {
            if (strength <= 0.001f)
            {
                return;
            }

            // The photo screen-blends the leak; plain alpha over the preview looks close
            // enough at a slightly lower opacity.
            var (r, g, b) = RecipeLook.LightLeakColor;
            var colour = Color.FromRgb(r, g, b);
            float radius = Math.Max(rect.Width, rect.Height) * RecipeLook.LightLeakRadius;
            var centre = new PointF(rect.X + (rect.Width * RecipeLook.LightLeakX), rect.Y + (rect.Height * RecipeLook.LightLeakY));
            float core = Math.Clamp(strength * 0.6f, 0f, 1f);
            var paint = new RadialGradientPaint
            {
                Center = new Point(0.5, 0.5),
                Radius = 0.5,
                GradientStops =
                [
                    new PaintGradientStop(0f, colour.WithAlpha(core)),
                    new PaintGradientStop(0.45f, colour.WithAlpha(core / 3f)),
                    new PaintGradientStop(1f, colour.WithAlpha(0f)),
                ],
            };

            var square = new RectF(centre.X - radius, centre.Y - radius, radius * 2, radius * 2);
            canvas.SaveState();
            canvas.ClipRectangle(rect);
            canvas.SetFillPaint(paint, square);
            canvas.FillRectangle(square);
            canvas.RestoreState();
        }

        private static void DrawVignette(ICanvas canvas, RectF rect, float strength)
        {
            if (strength <= 0.001f)
            {
                return;
            }

            float radius = MathF.Sqrt((rect.Width * rect.Width) + (rect.Height * rect.Height)) / 2f;
            var paint = new RadialGradientPaint
            {
                Center = new Point(0.5, 0.5),
                Radius = 0.5,
                GradientStops =
                [
                    new PaintGradientStop(0f, Colors.Transparent),
                    new PaintGradientStop(0.55f, Colors.Transparent),
                    new PaintGradientStop(1f, Colors.Black.WithAlpha(Math.Clamp(strength, 0f, 1f))),
                ],
            };

            // The gradient is relative to the rectangle it fills: use a square on the
            // half-diagonal so the falloff is circular, as in the final photo.
            var square = new RectF(rect.Center.X - radius, rect.Center.Y - radius, radius * 2, radius * 2);
            canvas.SaveState();
            canvas.ClipRectangle(rect);
            canvas.SetFillPaint(paint, square);
            canvas.FillRectangle(square);
            canvas.RestoreState();
        }

        private static void DrawDateStamp(ICanvas canvas, RectF rect, string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            float shortSide = Math.Min(rect.Width, rect.Height);
            float size = Math.Max(9f, shortSide * RecipeLook.DateStampHeight);
            float margin = shortSide * RecipeLook.DateStampMargin;
            var (r, g, b) = RecipeLook.DateStampColor;

            canvas.SaveState();
            canvas.Font = new Microsoft.Maui.Graphics.Font("monospace", 700);
            canvas.FontSize = size;
            var ink = Color.FromRgb(r, g, b);
            canvas.FontColor = ink.WithAlpha(0.92f);
            canvas.SetShadow(new SizeF(0, 0), size * 0.35f, ink.WithAlpha(0.6f));
            var box = new RectF(rect.X, rect.Bottom - margin - (size * 1.3f), rect.Width - margin, size * 1.3f);
            canvas.DrawString(text, box, HorizontalAlignment.Right, VerticalAlignment.Bottom);
            canvas.RestoreState();
        }
    }
}
