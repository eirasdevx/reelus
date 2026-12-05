using ReelUs.Core.Imaging;
using ReelUs.Core.Models;
using SkiaSharp;

namespace ReelUs.Core.Tests;

public class PhotoPipelineTests
{
    private readonly PhotoProcessor _processor = new();
    private static readonly ImageLimits Limits = ImageLimits.LocalCapture;
    private static readonly byte[] Input = TestImages.Jpeg(480, 320);

    [Fact]
    public void Catalogue_profiles_are_valid_and_complete()
    {
        Assert.Empty(ProfileCatalog.ValidateAll());
        Assert.Equal(
            ["original", "golden400", "portrait160", "vivid100", "vintage200", "expired98", "cross200", "cine500t", "night800",
             "mono400", "mono3200", "sepia", "instant", "disposable", "flash27", "ccd2005", "digi2000"],
            ProfileCatalog.Films.Select(f => f.Id));
        Assert.Equal(["standard", "fisheye", "softfocus"], ProfileCatalog.Lenses.Select(l => l.Id));
        Assert.Equal(["natural", "retro", "cinematic", "matte", "vivid"], ProfileCatalog.Styles.Select(s => s.Id));
    }

    [Fact]
    public void Each_film_has_a_distinct_look()
    {
        // Comparing the looks (not mean colours of a photo) keeps this exact for any catalogue size.
        var looks = ProfileCatalog.Films.Select(f => RecipeLook.From(new PhotoRecipe(f.Id, "standard", "natural", 1f))).ToList();

        for (int i = 0; i < looks.Count; i++)
        {
            for (int j = i + 1; j < looks.Count; j++)
            {
                float colour = looks[i].ColorMatrix4x5.Zip(looks[j].ColorMatrix4x5, (a, b) => Math.Abs(a - b)).Max();
                bool effects = Math.Abs(looks[i].Vignette - looks[j].Vignette) > 0.05f
                    || Math.Abs(looks[i].LightLeak - looks[j].LightLeak) > 0.05f
                    || looks[i].DateStamp != looks[j].DateStamp;
                Assert.True(colour > 0.02f || effects, $"{ProfileCatalog.Films[i].Id} vs {ProfileCatalog.Films[j].Id} look the same");
            }
        }
    }

    [Fact]
    public void Every_film_develops_a_valid_photo()
    {
        foreach (var film in ProfileCatalog.Films)
        {
            var result = _processor.Process(Input, new PhotoRecipe(film.Id, "standard", "natural", 1f), Limits, 7, new DateTime(2026, 12, 3));
            Assert.Equal(ImageFormatKind.Jpeg, ImageInspector.DetectFormat(result.Jpeg));
        }
    }

    [Fact]
    public void Date_stamp_prints_the_date_in_the_bottom_right_corner_only()
    {
        // Linux CI images may have no system fonts at all; then there is nothing to print.
        using (var typeface = SKTypeface.FromFamilyName("monospace", SKFontStyle.Bold) ?? SKTypeface.Default)
        {
            if (typeface.GlyphCount == 0) Assert.Skip("No system fonts available.");
        }

        var recipe = PhotoRecipe.Default with { FilmId = "ccd2005" };
        using var a =SKBitmap.Decode(_processor.Process(Input, recipe, Limits, 1, new DateTime(2026, 12, 3)).Jpeg);
        using var b = SKBitmap.Decode(_processor.Process(Input, recipe, Limits, 1, new DateTime(2019, 7, 28)).Jpeg);

        // Same photo, different date: only the stamp area may change.
        Assert.Equal(0, RegionDifference(a, b, 0, 0, a.Width / 2, a.Height / 2));
        Assert.True(RegionDifference(a, b, a.Width / 2, a.Height * 3 / 4, a.Width, a.Height) > 0);
    }

    [Fact]
    public void Light_leak_warms_the_top_right_corner()
    {
        var recipe = new PhotoRecipe("expired98", "standard", "natural", 1f);
        Assert.True(RecipeLook.From(recipe).LightLeak > 0);
        Assert.Equal(0f, RecipeLook.From(recipe with { Intensity = 0f }).LightLeak);

        using var bitmap = SKBitmap.Decode(_processor.Process(Input, recipe, Limits, 1).Jpeg);
        var corner = bitmap.GetPixel(bitmap.Width - 4, (int)(bitmap.Height * RecipeLook.LightLeakY));
        Assert.True(corner.Red > corner.Blue, $"corner {corner} should be warm");
    }

    [Fact]
    public void Sepia_tones_a_grey_brown()
    {
        var look = RecipeLook.From(new PhotoRecipe("sepia", "standard", "natural", 1f));
        var (r, g, b) = look.Color.Apply(0.5f, 0.5f, 0.5f);
        Assert.True(r > g && g > b, $"({r:F3}, {g:F3}, {b:F3}) is not sepia");
    }

    [Fact]
    public void Date_stamp_uses_the_classic_camera_format()
    {
        Assert.Equal("'26 12 03", RecipeLook.FormatDateStamp(new DateTime(2026, 12, 3)));
        Assert.Equal("'26 12 03  18:05", DateStampFormats.Format(new DateTime(2026, 12, 3, 18, 5, 59), DateStampFormat.YearMonthDayTime));
        Assert.Equal("03 12 '26", DateStampFormats.Format(new DateTime(2026, 12, 3), DateStampFormat.DayMonthYear));
        Assert.Equal("12 03 '26", DateStampFormats.Format(new DateTime(2026, 12, 3), DateStampFormat.MonthDayYear));
        Assert.Equal("03 12 '26  07:45", DateStampFormats.Format(new DateTime(2026, 12, 3, 7, 45, 0), DateStampFormat.DayMonthYearTime));
        Assert.Equal("07:45", DateStampFormats.Format(new DateTime(2026, 12, 3, 7, 45, 0), DateStampFormat.TimeOnly));
    }

    [Fact]
    public void Date_stamp_setting_overrides_the_film()
    {
        var plain = PhotoRecipe.Default; // película sin fechador
        var stamped = ProfileCatalog.Films.First(f => f.DateStamp);
        var withStamp = PhotoRecipe.Default with { FilmId = stamped.Id };
        var date = new DateTime(2026, 12, 4, 9, 30, 0);

        Assert.False(RecipeLook.From(plain).DateStamp);
        Assert.True(RecipeLook.From(withStamp).DateStamp);

        Assert.True(RecipeLook.From(plain, new DateStampOptions(DateStampMode.Always, DateStampFormat.YearMonthDay)).DateStamp);
        Assert.True(RecipeLook.From(plain with { Intensity = 0f }, new DateStampOptions(DateStampMode.Always, DateStampFormat.YearMonthDay)).DateStamp);
        Assert.False(RecipeLook.From(withStamp, new DateStampOptions(DateStampMode.Never, DateStampFormat.YearMonthDayTime)).DateStamp);
        Assert.Null(RecipeLook.From(withStamp, new DateStampOptions(DateStampMode.Never, DateStampFormat.YearMonthDayTime)).DateStampText(date));

        Assert.Equal("'26 12 04  09:30", RecipeLook.From(plain, new DateStampOptions(DateStampMode.Always, DateStampFormat.YearMonthDayTime)).DateStampText(date));
        Assert.Equal("'26 12 04", RecipeLook.From(withStamp, new DateStampOptions(DateStampMode.Film, DateStampFormat.YearMonthDay)).DateStampText(date));
        Assert.Equal("04 12 '26", RecipeLook.From(withStamp, new DateStampOptions(DateStampMode.Film, DateStampFormat.DayMonthYear)).DateStampText(date));
        Assert.All(DateStampFormats.All, f => Assert.Equal(f.Format, DateStampFormats.FromId(f.Id)));
        Assert.Equal(DateStampFormat.YearMonthDay, DateStampFormats.FromId("desconocido"));
    }

    [Fact]
    public void Always_date_stamp_is_printed_on_a_film_without_one()
    {
        using (var typeface = SKTypeface.FromFamilyName("monospace", SKFontStyle.Bold) ?? SKTypeface.Default)
        {
            if (typeface.GlyphCount == 0) Assert.Skip("No system fonts available.");
        }

        var date = new DateTime(2026, 12, 4, 21, 15, 0);
        var plain = _processor.Process(Input, PhotoRecipe.Default, Limits, 1, date).Jpeg;
        var stamped = _processor.Process(Input, PhotoRecipe.Default, Limits, 1, date, new DateStampOptions(DateStampMode.Always, DateStampFormat.YearMonthDayTime)).Jpeg;

        using var a = SKBitmap.Decode(plain);
        using var b = SKBitmap.Decode(stamped);
        Assert.True(RegionDifference(a, b, a.Width / 2, a.Height * 3 / 4, a.Width, a.Height) > 0, "the stamp should change the bottom-right corner");
        Assert.Equal(0, RegionDifference(a, b, 0, 0, a.Width / 2, a.Height / 2));
    }

    private static int RegionDifference(SKBitmap a, SKBitmap b, int x0, int y0, int x1, int y1)
    {
        int changed = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                SKColor p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                if (Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 6) changed++;
            }
        }

        return changed;
    }
    [Fact]
    public void Golden_is_warmer_and_night_is_cooler_than_original()
    {
        var original = TestImages.MeanColor(_processor.Process(Input, PhotoRecipe.Default, Limits, 1).Jpeg);
        var golden = TestImages.MeanColor(_processor.Process(Input, PhotoRecipe.Default with { FilmId = "golden400" }, Limits, 1).Jpeg);
        var night = TestImages.MeanColor(_processor.Process(Input, PhotoRecipe.Default with { FilmId = "night800" }, Limits, 1).Jpeg);

        Assert.True(golden.R - golden.B > original.R - original.B);
        Assert.True(night.B - night.R > original.B - original.R);
    }

    [Fact]
    public void Mono_produces_grey_pixels()
    {
        var result = _processor.Process(Input, PhotoRecipe.Default with { FilmId = "mono400" }, Limits, 3);
        using var bitmap = SKBitmap.Decode(result.Jpeg);
        for (int y = 0; y < bitmap.Height; y += 17)
        {
            for (int x = 0; x < bitmap.Width; x += 17)
            {
                var c = bitmap.GetPixel(x, y);
                Assert.InRange(Math.Max(Math.Abs(c.Red - c.Green), Math.Abs(c.Green - c.Blue)), 0, 6); // JPEG chroma tolerance
            }
        }
    }

    [Fact]
    public void Same_input_recipe_and_seed_is_deterministic()
    {
        var recipe = new PhotoRecipe("vintage200", "softfocus", "retro", 0.8f);
        var a = _processor.Process(Input, recipe, Limits, 42);
        var b = _processor.Process(Input, recipe, Limits, 42);
        Assert.Equal(a.Jpeg, b.Jpeg);
    }

    [Fact]
    public void Zero_intensity_keeps_image_close_to_original()
    {
        var neutral = TestImages.MeanColor(_processor.Process(Input, PhotoRecipe.Default, Limits, 1).Jpeg);
        var zero = TestImages.MeanColor(_processor.Process(Input, new PhotoRecipe("night800", "fisheye", "cinematic", 0f), Limits, 1).Jpeg);
        Assert.InRange(Math.Abs(neutral.R - zero.R) + Math.Abs(neutral.G - zero.G) + Math.Abs(neutral.B - zero.B), 0, 3);
    }

    [Fact]
    public void Fisheye_magnifies_the_centre()
    {
        // The black square sits at the top-left corner; barrel distortion keeps corners anchored
        // but pulls content toward the centre, so the square shrinks.
        var standard = _processor.Process(Input, PhotoRecipe.Default, Limits, 1);
        var fisheye = _processor.Process(Input, PhotoRecipe.Default with { LensId = "fisheye" }, Limits, 1);
        Assert.Equal((standard.Width, standard.Height), (fisheye.Width, fisheye.Height));
        Assert.True(CountDark(fisheye.Jpeg) < CountDark(standard.Jpeg));
    }

    [Fact]
    public void Soft_focus_brightens_through_glow()
    {
        var standard = TestImages.MeanColor(_processor.Process(Input, PhotoRecipe.Default, Limits, 1).Jpeg);
        var soft = TestImages.MeanColor(_processor.Process(Input, PhotoRecipe.Default with { LensId = "softfocus" }, Limits, 1).Jpeg);
        Assert.True(soft.R + soft.G + soft.B > standard.R + standard.G + standard.B);
    }

    [Fact]
    public void Styles_change_the_result()
    {
        var natural = _processor.Process(Input, PhotoRecipe.Default, Limits, 1).Jpeg;
        var retro = _processor.Process(Input, PhotoRecipe.Default with { StyleId = "retro" }, Limits, 1).Jpeg;
        var cinematic = _processor.Process(Input, PhotoRecipe.Default with { StyleId = "cinematic" }, Limits, 1).Jpeg;
        Assert.NotEqual(natural, retro);
        Assert.NotEqual(natural, cinematic);
        Assert.NotEqual(retro, cinematic);
    }

    [Fact]
    public void Invalid_recipe_is_rejected()
    {
        Assert.False(new PhotoRecipe("../../etc", "standard", "natural", 1).IsValid);
        Assert.False(new PhotoRecipe("original", "standard", "natural", 2).IsValid);
        Assert.False(new PhotoRecipe("original", "standard", "natural", float.NaN).IsValid);
        Assert.Throws<ArgumentException>(() => _processor.Process(Input, new PhotoRecipe("x", "y", "z", 1), Limits, 1));
    }

    [Fact]
    public void Output_and_thumbnail_are_jpeg_without_metadata()
    {
        var result = _processor.Process(TestImages.WithFakeExifGps(Input), new PhotoRecipe("golden400", "standard", "cinematic", 1), Limits, 9);
        Assert.Equal(ImageFormatKind.Jpeg, ImageInspector.DetectFormat(result.Jpeg));
        Assert.Equal(ImageFormatKind.Jpeg, ImageInspector.DetectFormat(result.Thumbnail));
        Assert.False(TestImages.ContainsAscii(result.Jpeg, "GPSLatitude"));
    }

    [Fact]
    public void Cancellation_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => _processor.Process(Input, PhotoRecipe.Default, Limits, 1, cancellationToken: cts.Token));
    }

    [Fact]
    public void Color_matrix_saturation_zero_is_grey()
    {
        var (r, g, b) = ColorMatrix.Saturation(0).Apply(0.9f, 0.2f, 0.1f);
        Assert.Equal(r, g, 3);
        Assert.Equal(g, b, 3);
    }

    private static int CountDark(byte[] jpeg)
    {
        using var bitmap = SKBitmap.Decode(jpeg);
        int count = 0;
        for (int y = 0; y < bitmap.Height / 3; y++)
        {
            for (int x = 0; x < bitmap.Width / 3; x++)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.Red + c.Green + c.Blue < 90) count++;
            }
        }

        return count;
    }
}
