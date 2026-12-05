namespace ReelUs.Mobile.Controls;

/// <summary>
/// A 35 mm film canister, drawn: metal caps, coloured label and the film leader poking out.
/// Before developing only the short leader shows; once developed the strip is pulled out with
/// its frames. Purely decorative (input transparent), sizes itself to its rectangle.
/// </summary>
public sealed class FilmCanister : GraphicsView
{
    public static readonly BindableProperty LabelColorProperty =
        BindableProperty.Create(nameof(LabelColor), typeof(Color), typeof(FilmCanister), Color.FromArgb("#F2B705"), propertyChanged: Redraw);

    public static readonly BindableProperty LabelTextProperty =
        BindableProperty.Create(nameof(LabelText), typeof(string), typeof(FilmCanister), "REELUS", propertyChanged: Redraw);

    public static readonly BindableProperty ExposuresProperty =
        BindableProperty.Create(nameof(Exposures), typeof(string), typeof(FilmCanister), string.Empty, propertyChanged: Redraw);

    public static readonly BindableProperty IsDevelopedProperty =
        BindableProperty.Create(nameof(IsDeveloped), typeof(bool), typeof(FilmCanister), false, propertyChanged: Redraw);

    public static readonly BindableProperty IsDimmedProperty =
        BindableProperty.Create(nameof(IsDimmed), typeof(bool), typeof(FilmCanister), false, propertyChanged: Redraw);

    public FilmCanister()
    {
        InputTransparent = true;
        BackgroundColor = Colors.Transparent;
        Drawable = new CanisterDrawable(this);
    }

    public Color LabelColor
    {
        get => (Color)GetValue(LabelColorProperty);
        set => SetValue(LabelColorProperty, value);
    }

    public string LabelText
    {
        get => (string)GetValue(LabelTextProperty);
        set => SetValue(LabelTextProperty, value);
    }

    /// <summary>Big number on the label (shots left / photos).</summary>
    public string Exposures
    {
        get => (string)GetValue(ExposuresProperty);
        set => SetValue(ExposuresProperty, value);
    }

    public bool IsDeveloped
    {
        get => (bool)GetValue(IsDevelopedProperty);
        set => SetValue(IsDevelopedProperty, value);
    }

    public bool IsDimmed
    {
        get => (bool)GetValue(IsDimmedProperty);
        set => SetValue(IsDimmedProperty, value);
    }

    private static void Redraw(BindableObject bindable, object oldValue, object newValue) =>
        ((FilmCanister)bindable).Invalidate();

    private sealed class CanisterDrawable(FilmCanister owner) : IDrawable
    {
        private static readonly Color Metal = Color.FromArgb("#3A3633");
        private static readonly Color MetalLight = Color.FromArgb("#6E6862");
        private static readonly Color FilmBase = Color.FromArgb("#5C3A1C");
        private static readonly Color FilmEdge = Color.FromArgb("#2E1D0F");
        private static readonly Color Ink = Color.FromArgb("#191412");

        public void Draw(ICanvas canvas, RectF rect)
        {
            if (rect.Width < 20 || rect.Height < 40)
            {
                return;
            }

            canvas.Antialias = true;
            float bodyW = Math.Min(rect.Width * 0.5f, rect.Height * 0.48f);
            float capH = rect.Height * 0.09f;
            float left = rect.X + 4;
            float top = rect.Y + capH + 4;
            float bottom = rect.Bottom - capH - 2;
            float right = left + bodyW;

            DrawLeader(canvas, rect, right, top, bottom);

            // Spool knob on top.
            float knobW = bodyW * 0.32f;
            canvas.FillColor = Metal;
            canvas.FillRoundedRectangle(left + ((bodyW - knobW) / 2f), rect.Y, knobW, capH + 6, 2);

            // Caps.
            canvas.FillColor = Metal;
            canvas.FillRoundedRectangle(left - 2, top - capH, bodyW + 4, capH + 2, 3);
            canvas.FillRoundedRectangle(left - 2, bottom - 2, bodyW + 4, capH + 2, 3);
            canvas.FillColor = MetalLight.WithAlpha(0.55f);
            canvas.FillRectangle(left, top - capH + 2, bodyW, 2);
            canvas.FillRectangle(left, bottom + 1, bodyW, 2);

            // Body with the label colour, cylinder shading on both sides.
            var label = owner.IsDimmed ? Color.FromArgb("#5A5048") : owner.LabelColor;
            canvas.FillColor = label;
            canvas.FillRectangle(left, top, bodyW, bottom - top);
            canvas.FillColor = Colors.White.WithAlpha(0.22f);
            canvas.FillRectangle(left + (bodyW * 0.14f), top, bodyW * 0.1f, bottom - top);
            canvas.FillColor = Colors.Black.WithAlpha(0.22f);
            canvas.FillRectangle(right - (bodyW * 0.18f), top, bodyW * 0.18f, bottom - top);

            // Dark band with the brand, like the stripe on a real canister.
            float bandH = (bottom - top) * 0.2f;
            canvas.FillColor = Ink.WithAlpha(0.88f);
            canvas.FillRectangle(left, top + ((bottom - top) * 0.12f), bodyW, bandH);

            canvas.SaveState();
            canvas.Font = new Microsoft.Maui.Graphics.Font("monospace", 700);
            canvas.FontColor = label;
            canvas.FontSize = Math.Clamp(bandH * 0.42f, 6f, 11f);
            canvas.DrawString(owner.LabelText, left, top + ((bottom - top) * 0.12f), bodyW, bandH, HorizontalAlignment.Center, VerticalAlignment.Center);

            if (!string.IsNullOrEmpty(owner.Exposures))
            {
                canvas.FontColor = Ink;
                canvas.FontSize = Math.Clamp(bodyW * 0.42f, 10f, 22f);
                float numTop = top + ((bottom - top) * 0.4f);
                canvas.DrawString(owner.Exposures, left, numTop, bodyW, (bottom - top) * 0.36f, HorizontalAlignment.Center, VerticalAlignment.Center);
                canvas.FontSize = Math.Clamp(bodyW * 0.15f, 5f, 8f);
                canvas.DrawString("EXP", left, numTop + ((bottom - top) * 0.3f), bodyW, (bottom - top) * 0.16f, HorizontalAlignment.Center, VerticalAlignment.Center);
            }

            canvas.RestoreState();
        }

        /// <summary>Short tongue before developing; the pulled-out strip with frames after.</summary>
        private void DrawLeader(ICanvas canvas, RectF rect, float bodyRight, float top, float bottom)
        {
            float stripH = (bottom - top) * 0.62f;
            float y = top + (((bottom - top) - stripH) / 2f);
            float end = owner.IsDeveloped ? rect.Right - 2 : bodyRight + Math.Min(rect.Width * 0.3f, stripH * 0.55f);
            var film = owner.IsDimmed ? Color.FromArgb("#3F3732") : FilmBase;

            var path = new PathF();
            path.MoveTo(bodyRight - 4, y);
            if (owner.IsDeveloped)
            {
                path.LineTo(end, y);
                path.LineTo(end, y + stripH);
            }
            else
            {
                // The classic angled leader tip.
                path.LineTo(end - (stripH * 0.25f), y);
                path.LineTo(end, y + (stripH * 0.45f));
                path.LineTo(end, y + stripH);
            }

            path.LineTo(bodyRight - 4, y + stripH);
            path.Close();
            canvas.FillColor = film;
            canvas.FillPath(path);

            // Sprocket holes along both edges.
            float hole = Math.Max(2f, stripH * 0.09f);
            canvas.FillColor = FilmEdge;
            for (float x = bodyRight + 2; x < end - (hole * 2); x += hole * 2.4f)
            {
                canvas.FillRoundedRectangle(x, y + (hole * 0.6f), hole, hole, 0.8f);
                canvas.FillRoundedRectangle(x, y + stripH - (hole * 1.6f), hole, hole, 0.8f);
            }

            if (!owner.IsDeveloped)
            {
                return;
            }

            // Developed: frames show through the strip.
            float frameH = stripH - (hole * 4.4f);
            float frameW = frameH * 1.4f;
            float frameY = y + (hole * 2.2f);
            canvas.FillColor = Color.FromArgb("#C99A5B").WithAlpha(owner.IsDimmed ? 0.25f : 0.55f);
            for (float x = bodyRight + 6; x + frameW < end - 2; x += frameW + 5)
            {
                canvas.FillRoundedRectangle(x, frameY, frameW, frameH, 1.5f);
            }
        }
    }
}
