using Microsoft.Maui.Controls.Shapes;

namespace ReelUs.Mobile.Controls;

// Piezas de marca que se repiten por toda la app (lenguaje visual de Carretazo).
// Se construyen en código y leen los colores con SetDynamicResource para seguir
// el cambio de tema en caliente, igual que el resto de estilos.

/// <summary>Rótulo de sección: versalitas monoespaciadas y la banda al lado.</summary>
public sealed class SectionHeader : Grid
{
    public static readonly BindableProperty TextProperty =
        BindableProperty.Create(nameof(Text), typeof(string), typeof(SectionHeader), string.Empty,
            propertyChanged: (b, _, n) => ((SectionHeader)b)._label.Text = (string)n);

    private readonly Label _label = new() { VerticalOptions = LayoutOptions.Center };

    public SectionHeader()
    {
        ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)];
        ColumnSpacing = 10;
        Margin = new Thickness(0, 8, 0, 2);
        _label.SetDynamicResource(StyleProperty, "Rotulo");

        var band = new BoxView { MinimumWidthRequest = 12 };
        band.SetDynamicResource(StyleProperty, "BandThin");

        this.Add(_label, 0);
        this.Add(band, 1);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}

/// <summary>Cabecera de pantalla: titular "black" y la banda debajo.</summary>
public sealed class PageHeader : VerticalStackLayout
{
    public static readonly BindableProperty TitleProperty =
        BindableProperty.Create(nameof(Title), typeof(string), typeof(PageHeader), string.Empty,
            propertyChanged: (b, _, n) => ((PageHeader)b)._title.Text = (string)n);

    public static readonly BindableProperty SubtitleProperty =
        BindableProperty.Create(nameof(Subtitle), typeof(string), typeof(PageHeader), null,
            propertyChanged: (b, _, n) =>
            {
                var header = (PageHeader)b;
                header._subtitle.Text = (string?)n;
                header._subtitle.IsVisible = !string.IsNullOrEmpty((string?)n);
            });

    private readonly Label _title = new() { LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _subtitle = new() { IsVisible = false };

    public PageHeader()
    {
        Spacing = 6;
        Margin = new Thickness(0, 4, 0, 10);
        _title.SetDynamicResource(StyleProperty, "Display");
        _subtitle.SetDynamicResource(StyleProperty, "Caption");

        var band = new BoxView { Margin = new Thickness(0, 8, 0, 0) };
        band.SetDynamicResource(StyleProperty, "Band");

        Add(_title);
        Add(_subtitle);
        Add(band);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }
}

/// <summary>
/// El frontal de la caja en pequeño: cartón amarillo, rótulo en negro y la banda
/// roja debajo. La tinta es negra en los dos temas (el rojo sobre amarillo no
/// llega al contraste mínimo, por eso el rojo se queda en la banda).
/// </summary>
public sealed class BrandHeader : ContentView
{
    public static readonly BindableProperty KickerProperty =
        BindableProperty.Create(nameof(Kicker), typeof(string), typeof(BrandHeader), string.Empty,
            propertyChanged: (b, _, n) => ((BrandHeader)b)._kicker.Text = (string)n);

    public static readonly BindableProperty TitleProperty =
        BindableProperty.Create(nameof(Title), typeof(string), typeof(BrandHeader), string.Empty,
            propertyChanged: (b, _, n) => ((BrandHeader)b)._title.Text = (string)n);

    public static readonly BindableProperty TagProperty =
        BindableProperty.Create(nameof(Tag), typeof(string), typeof(BrandHeader), "35 MM",
            propertyChanged: (b, _, n) =>
            {
                var header = (BrandHeader)b;
                header._tag.Text = (string)n;
                header._tagBox.IsVisible = !string.IsNullOrEmpty((string)n);
            });

    private readonly Label _kicker = new() { LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _title = new() { LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _tag = new() { Text = "35 MM", TextColor = Colors.White };
    private readonly Border _tagBox;

    public BrandHeader()
    {
        var boxInk = (Color)Application.Current!.Resources["BoxInk"];
        var boxInkSoft = (Color)Application.Current.Resources["BoxInkSoft"];

        _kicker.SetDynamicResource(StyleProperty, "Mono");
        _kicker.FontSize = 10;
        _kicker.CharacterSpacing = 2.2;
        _kicker.TextTransform = TextTransform.Uppercase;
        _kicker.TextColor = boxInkSoft;

        _title.SetDynamicResource(StyleProperty, "DisplayLarge");
        _title.TextColor = boxInk;
        _title.TextTransform = TextTransform.Uppercase;

        _tag.SetDynamicResource(StyleProperty, "BadgeText");
        _tag.TextColor = Colors.White;

        _tagBox = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 3 },
            StrokeThickness = 0,
            Padding = new Thickness(9, 5),
            VerticalOptions = LayoutOptions.Start,
            Content = _tag,
        };
        _tagBox.SetDynamicResource(BackgroundColorProperty, "BrandRed");

        var face = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
            ColumnSpacing = 12,
            Padding = new Thickness(16, 15, 16, 14),
        };
        face.SetDynamicResource(BackgroundColorProperty, "Yellow");
        face.Add(new VerticalStackLayout { Spacing = 4, Children = { _kicker, _title } }, 0);
        face.Add(_tagBox, 1);

        var redStrip = new BoxView { HeightRequest = 6 };
        redStrip.SetDynamicResource(BoxView.ColorProperty, "BrandRed");

        Content = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 9 },
            Stroke = (Color)Application.Current.Resources["BoxEdge"],
            StrokeThickness = 1,
            Padding = 0,
            Margin = new Thickness(0, 8, 0, 14),
            Content = new VerticalStackLayout { Spacing = 0, Children = { face, redStrip } },
        };
    }

    public string Kicker
    {
        get => (string)GetValue(KickerProperty);
        set => SetValue(KickerProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Distintivo rojo de la esquina ("35 MM"). Vacío lo oculta.</summary>
    public string Tag
    {
        get => (string)GetValue(TagProperty);
        set => SetValue(TagProperty, value);
    }
}

/// <summary>La cinta perforada: una fila de perforaciones sobre el fondo de tarjeta.</summary>
public sealed class SprocketStrip : GraphicsView
{
    public static readonly BindableProperty HoleColorProperty =
        BindableProperty.Create(nameof(HoleColor), typeof(Color), typeof(SprocketStrip), Colors.Gray,
            propertyChanged: (b, _, _) => ((SprocketStrip)b).Invalidate());

    public SprocketStrip()
    {
        HeightRequest = 23;
        InputTransparent = true;
        Drawable = new SprocketDrawable(this);
        this.SetDynamicResource(BackgroundColorProperty, "CardBg");
        this.SetDynamicResource(HoleColorProperty, "Sprocket");
    }

    public Color HoleColor
    {
        get => (Color)GetValue(HoleColorProperty);
        set => SetValue(HoleColorProperty, value);
    }

    private sealed class SprocketDrawable(SprocketStrip owner) : IDrawable
    {
        private const float Period = 23f;
        private const float HoleWidth = 9f;
        private const float HoleHeight = 7f;

        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            canvas.FillColor = owner.HoleColor.WithAlpha(0.85f);
            float y = (dirtyRect.Height - HoleHeight) / 2f;
            // Centrada, como el background-position: center de la web.
            int count = (int)(dirtyRect.Width / Period) + 2;
            float start = (dirtyRect.Width - (count * Period)) / 2f + (Period - HoleWidth) / 2f;
            for (int i = 0; i < count; i++)
            {
                canvas.FillRoundedRectangle(start + (i * Period), y, HoleWidth, HoleHeight, 1.5f);
            }
        }
    }
}
