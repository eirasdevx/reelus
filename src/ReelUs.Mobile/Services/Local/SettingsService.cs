using ReelUs.Core.Imaging;
using ReelUs.Core.Models;

namespace ReelUs.Mobile.Services.Local;

/// <summary>Non-sensitive user preferences only. Credentials never go to Preferences.</summary>
public sealed class SettingsService
{
    private const string KeepOriginalsKey = "keep_originals";
    private const string IntensityKey = "effect_intensity";
    private const string FilmKey = "last_film";
    private const string LensKey = "last_lens";
    private const string StyleKey = "last_style";
    private const string ThemeKey = "theme";
    private const string DateStampModeKey = "date_stamp_mode";
    private const string DateStampFormatKey = "date_stamp_format";

    public const string DateStampFilm = "carrete";
    public const string DateStampAlways = "siempre";
    public const string DateStampNever = "nunca";

    public const string ThemeAuto = "auto";
    public const string ThemeLight = "claro";
    public const string ThemeDark = "oscuro";

    /// <summary>"auto" sigue al sistema; "claro" y "oscuro" lo fuerzan. Valores desconocidos → auto.</summary>
    public string Theme
    {
        get
        {
            string value = Preferences.Default.Get(ThemeKey, ThemeAuto);
            return value is ThemeLight or ThemeDark ? value : ThemeAuto;
        }
        set => Preferences.Default.Set(ThemeKey, value is ThemeLight or ThemeDark ? value : ThemeAuto);
    }

    /// <summary>Fechador: "carrete" (lo decide la película), "siempre" o "nunca", y su formato.</summary>
    public DateStampOptions DateStamp
    {
        get => new(
            ModeFromId(Preferences.Default.Get(DateStampModeKey, DateStampFilm)),
            DateStampFormats.FromId(Preferences.Default.Get(DateStampFormatKey, DateStampFormats.All[0].Id)));
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Preferences.Default.Set(DateStampModeKey, IdOf(value.Mode));
            Preferences.Default.Set(DateStampFormatKey, DateStampFormats.IdOf(value.Format));
        }
    }

    /// <summary>Valores desconocidos → "según carrete", como antes.</summary>
    public static DateStampMode ModeFromId(string? id) => id switch
    {
        DateStampAlways => DateStampMode.Always,
        DateStampNever => DateStampMode.Never,
        _ => DateStampMode.Film,
    };

    public static string IdOf(DateStampMode mode) => mode switch
    {
        DateStampMode.Always => DateStampAlways,
        DateStampMode.Never => DateStampNever,
        _ => DateStampFilm,
    };

    public bool KeepOriginals
    {
        get => Preferences.Default.Get(KeepOriginalsKey, false);
        set => Preferences.Default.Set(KeepOriginalsKey, value);
    }

    public PhotoRecipe LastRecipe
    {
        get
        {
            var recipe = new PhotoRecipe(
                Preferences.Default.Get(FilmKey, ProfileCatalog.DefaultFilm.Id),
                Preferences.Default.Get(LensKey, ProfileCatalog.DefaultLens.Id),
                Preferences.Default.Get(StyleKey, ProfileCatalog.DefaultStyle.Id),
                Preferences.Default.Get(IntensityKey, 1f));
            return recipe.IsValid ? recipe : PhotoRecipe.Default; // tampered prefs fall back to defaults
        }
        set
        {
            if (!value.IsValid)
            {
                return;
            }

            Preferences.Default.Set(FilmKey, value.FilmId);
            Preferences.Default.Set(LensKey, value.LensId);
            Preferences.Default.Set(StyleKey, value.StyleId);
            Preferences.Default.Set(IntensityKey, value.Intensity);
        }
    }
}
