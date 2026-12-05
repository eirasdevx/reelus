namespace ReelUs.Core.Imaging;

/// <summary>
/// Built-in, validated profile catalogue. Adding a film stock = adding data here, not code.
/// </summary>
public static class ProfileCatalog
{
    // Orden = orden del selector: sin filtro, analógico, cine, blanco y negro, instantánea,
    // desechable y digital. Los ids existentes no cambian (las fotos guardadas los referencian).
    // Grano fino y discreto: solo en la foto final, nunca en el visor.
    public static IReadOnlyList<FilmProfile> Films { get; } =
    [
        new()
        {
            Id = "original",
            DisplayName = "ORIGINAL",
            Category = "Sin filtro",
            Description = "Imagen natural sin efectos.",
        },

        // ── Analógico ────────────────────────────────────────────────────────
        new()
        {
            Id = "golden400",
            DisplayName = "GOLDEN 400",
            Description = "Negativo de consumo: cálido, dorado y con grano fino.",
            Grade = new()
            {
                Exposure = 0.03f, Contrast = 1.08f, Saturation = 1.15f, Temperature = 0.55f, Tint = 0.05f,
                Fade = 0.08f, RedGain = 1.06f, GreenGain = 1.02f, BlueGain = 0.88f,
            },
            GrainAmount = 0.10f,
            GrainSize = 1.2f,
            Vignette = 0.15f,
        },
        new()
        {
            Id = "portrait160",
            DisplayName = "PORTRAIT 160",
            Description = "Negativo de retrato: pieles suaves, pastel y contraste bajo.",
            Grade = new()
            {
                Exposure = 0.04f, Contrast = 0.90f, Saturation = 0.86f, Temperature = 0.22f, Tint = 0.06f,
                Fade = 0.12f, RedGain = 1.03f, GreenGain = 1.01f, BlueGain = 0.96f,
                ToneBlue = 0.01f,
            },
            GrainAmount = 0.06f,
            Vignette = 0.10f,
        },
        new()
        {
            Id = "vivid100",
            DisplayName = "VIVID 100",
            Description = "Diapositiva: color saturado, cielos profundos y negros densos.",
            Grade = new()
            {
                Exposure = -0.02f, Contrast = 1.24f, Saturation = 1.40f, Temperature = -0.08f,
                RedGain = 1.0f, GreenGain = 1.03f, BlueGain = 1.06f,
            },
            GrainAmount = 0.05f,
            Vignette = 0.18f,
        },
        new()
        {
            Id = "vintage200",
            DisplayName = "VINTAGE 200",
            Description = "Colores desaturados, contraste suave y aspecto envejecido.",
            Grade = new()
            {
                Exposure = 0.02f, Contrast = 0.86f, Saturation = 0.70f, Temperature = 0.25f, Tint = 0.08f,
                Fade = 0.38f, RedGain = 1.04f, GreenGain = 1.0f, BlueGain = 0.90f,
            },
            GrainAmount = 0.14f,
            GrainSize = 1.5f,
            Vignette = 0.30f,
        },
        new()
        {
            Id = "expired98",
            DisplayName = "EXPIRED 98",
            Description = "Carrete caducado: dominante magenta, negros lavados y fuga de luz.",
            Grade = new()
            {
                Exposure = 0.05f, Contrast = 0.84f, Saturation = 0.72f, Temperature = 0.30f, Tint = 0.35f,
                Fade = 0.45f, RedGain = 1.06f, GreenGain = 0.94f, BlueGain = 0.92f,
                ToneRed = 0.03f, ToneGreen = -0.01f, ToneBlue = 0.02f,
            },
            GrainAmount = 0.18f,
            GrainSize = 1.5f,
            Vignette = 0.30f,
            LightLeak = 0.55f,
        },
        new()
        {
            Id = "cross200",
            DisplayName = "CROSS 200",
            Description = "Revelado cruzado: amarillos y verdes intensos, mucho contraste.",
            Grade = new()
            {
                Contrast = 1.32f, Saturation = 1.30f, Temperature = 0.15f, Tint = -0.25f,
                Fade = 0.05f, RedGain = 1.05f, GreenGain = 1.08f, BlueGain = 0.80f,
                ToneGreen = 0.02f, ToneBlue = 0.06f,
            },
            GrainAmount = 0.10f,
            Vignette = 0.40f,
        },

        // ── Cine ─────────────────────────────────────────────────────────────
        new()
        {
            Id = "cine500t",
            DisplayName = "CINE 500T",
            Category = "Cine",
            Description = "Película de cine para tungsteno: fría, sombras verdeazuladas.",
            Grade = new()
            {
                Contrast = 1.12f, Saturation = 0.95f, Temperature = -0.45f, Tint = -0.10f,
                Fade = 0.06f, RedGain = 0.97f, GreenGain = 1.0f, BlueGain = 1.08f,
                ToneRed = -0.01f, ToneGreen = 0.015f, ToneBlue = 0.025f,
            },
            GrainAmount = 0.10f,
            GrainSize = 1.3f,
            Vignette = 0.25f,
        },
        new()
        {
            Id = "night800",
            DisplayName = "NIGHT 800",
            Category = "Cine",
            Description = "Estética urbana nocturna, contraste pronunciado y tonos fríos.",
            Grade = new()
            {
                Exposure = -0.04f, Contrast = 1.30f, Saturation = 0.92f, Temperature = -0.60f, Tint = -0.05f,
                Fade = 0.10f, RedGain = 0.92f, GreenGain = 1.0f, BlueGain = 1.12f,
            },
            GrainAmount = 0.16f,
            GrainSize = 1.4f,
            Vignette = 0.35f,
        },

        // ── Blanco y negro ───────────────────────────────────────────────────
        new()
        {
            Id = "mono400",
            DisplayName = "MONO 400",
            Category = "B/N",
            Description = "Blanco y negro clásico, contraste moderado.",
            Grade = new() { Contrast = 1.12f, Saturation = 0f, Fade = 0.06f },
            GrainAmount = 0.18f,
            GrainSize = 1.3f,
            Vignette = 0.20f,
        },
        new()
        {
            Id = "mono3200",
            DisplayName = "MONO 3200",
            Category = "B/N",
            Description = "Blanco y negro forzado: negros profundos y mucho carácter.",
            Grade = new() { Exposure = -0.03f, Contrast = 1.45f, Saturation = 0f },
            GrainAmount = 0.26f,
            GrainSize = 1.6f,
            Vignette = 0.30f,
        },
        new()
        {
            Id = "sepia",
            DisplayName = "SEPIA",
            Category = "B/N",
            Description = "Copia virada al sepia, como las fotos de los abuelos.",
            Grade = new()
            {
                Contrast = 1.02f, Saturation = 0f, Fade = 0.22f,
                ToneRed = 0.07f, ToneGreen = 0.025f, ToneBlue = -0.05f,
            },
            GrainAmount = 0.14f,
            GrainSize = 1.3f,
            Vignette = 0.35f,
        },

        // ── Instantánea ──────────────────────────────────────────────────────
        new()
        {
            Id = "instant",
            DisplayName = "INSTANT",
            Category = "Instantánea",
            Description = "Foto instantánea: lavada, sombras cian y luces cálidas.",
            Grade = new()
            {
                Exposure = 0.05f, Contrast = 0.80f, Saturation = 0.78f, Temperature = 0.18f, Tint = -0.12f,
                Fade = 0.40f, RedGain = 1.02f, GreenGain = 1.04f, BlueGain = 0.96f,
                ToneRed = -0.005f, ToneGreen = 0.02f, ToneBlue = 0.03f,
            },
            GrainAmount = 0.06f,
            Vignette = 0.38f,
        },

        // ── Desechable ───────────────────────────────────────────────────────
        new()
        {
            Id = "disposable",
            DisplayName = "DESECHABLE",
            Category = "Desechable",
            Description = "Cámara desechable de día: color vivo, viñeta fuerte y fecha.",
            Grade = new()
            {
                Exposure = 0.04f, Contrast = 1.18f, Saturation = 1.12f, Temperature = 0.25f, Tint = -0.15f,
                Fade = 0.08f, RedGain = 1.04f, GreenGain = 1.05f, BlueGain = 0.92f,
            },
            GrainAmount = 0.12f,
            GrainSize = 1.2f,
            Vignette = 0.45f,
            DateStamp = true,
        },
        new()
        {
            Id = "flash27",
            DisplayName = "FLASH 27",
            Category = "Desechable",
            Description = "Desechable con flash de noche: luz dura, fondo oscuro y fecha.",
            Grade = new()
            {
                Exposure = 0.10f, Contrast = 1.28f, Saturation = 1.05f, Temperature = -0.05f,
                RedGain = 1.02f, BlueGain = 1.02f,
            },
            GrainAmount = 0.10f,
            Vignette = 0.60f,
            DateStamp = true,
        },

        // ── Digital ──────────────────────────────────────────────────────────
        new()
        {
            Id = "ccd2005",
            DisplayName = "CCD 2005",
            Category = "Digital",
            Description = "Compacta digital de los 2000: balance frío, color vivo, nitidez y fecha.",
            Grade = new()
            {
                Exposure = 0.04f, Contrast = 1.15f, Saturation = 1.22f, Temperature = -0.30f, Tint = 0.05f,
                RedGain = 0.98f, GreenGain = 1.0f, BlueGain = 1.08f,
            },
            Vignette = 0.05f,
            DateStamp = true,
        },
        new()
        {
            Id = "digi2000",
            DisplayName = "DIGI 2000",
            Category = "Digital",
            Description = "Primera cámara digital: dominante magenta, poco rango y ruido.",
            Grade = new()
            {
                Exposure = 0.06f, Contrast = 1.25f, Saturation = 0.90f, Temperature = -0.10f, Tint = 0.30f,
                Fade = 0.12f, RedGain = 1.03f, GreenGain = 0.95f, BlueGain = 1.04f,
            },
            GrainAmount = 0.08f,
            Vignette = 0.10f,
            DateStamp = true,
        },
    ];

    public static IReadOnlyList<LensProfile> Lenses { get; } =
    [
        new()
        {
            Id = "standard",
            DisplayName = "Standard",
            Description = "Procesamiento neutro.",
            Kind = LensKind.Standard,
        },
        new()
        {
            Id = "fisheye",
            DisplayName = "Fisheye",
            Description = "Distorsión geométrica de barril simulada digitalmente.",
            Kind = LensKind.Fisheye,
            DistortionStrength = 0.85f,
        },
        new()
        {
            Id = "softfocus",
            DisplayName = "Soft Focus",
            Description = "Difusión y suavidad luminosa simuladas digitalmente.",
            Kind = LensKind.SoftFocus,
            GlowRadius = 0.012f,
            GlowAmount = 0.55f,
        },
    ];

    public static IReadOnlyList<StyleProfile> Styles { get; } =
    [
        new()
        {
            Id = "natural",
            DisplayName = "Natural",
            Description = "Sin ajustes adicionales.",
        },
        new()
        {
            Id = "retro",
            DisplayName = "Retro",
            Description = "Tonos cálidos apagados y negros levantados.",
            Grade = new() { Contrast = 0.92f, Saturation = 0.85f, Temperature = 0.30f, Fade = 0.20f, RedGain = 1.03f, BlueGain = 0.95f },
            Vignette = 0.25f,
        },
        new()
        {
            Id = "cinematic",
            DisplayName = "Cinematic",
            Description = "Contraste de cine, sombras frías y viñeteado.",
            Grade = new() { Contrast = 1.14f, Saturation = 0.90f, Temperature = -0.15f, RedGain = 1.04f, GreenGain = 0.97f, BlueGain = 1.06f, Fade = 0.05f },
            Vignette = 0.35f,
        },
        new()
        {
            Id = "matte",
            DisplayName = "Mate",
            Description = "Negros levantados y contraste suave, acabado mate.",
            Grade = new() { Contrast = 0.90f, Saturation = 0.94f, Fade = 0.28f },
        },
        new()
        {
            Id = "vivid",
            DisplayName = "Vivo",
            Description = "Más color y algo más de contraste.",
            Grade = new() { Contrast = 1.08f, Saturation = 1.22f },
        },
    ];

    public static FilmProfile DefaultFilm => Films[0];
    public static LensProfile DefaultLens => Lenses[0];
    public static StyleProfile DefaultStyle => Styles[0];

    public static FilmProfile? FindFilm(string? id) => Films.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.Ordinal));
    public static LensProfile? FindLens(string? id) => Lenses.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.Ordinal));
    public static StyleProfile? FindStyle(string? id) => Styles.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    /// <summary>Returns the list of invalid parameters across the whole catalogue (empty = valid).</summary>
    public static IReadOnlyList<string> ValidateAll() =>
        Films.SelectMany(f => f.Validate())
            .Concat(Lenses.SelectMany(l => l.Validate()))
            .Concat(Styles.SelectMany(s => s.Validate()))
            .ToList();
}
