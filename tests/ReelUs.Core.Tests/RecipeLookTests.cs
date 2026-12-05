using ReelUs.Core.Imaging;
using ReelUs.Core.Models;

namespace ReelUs.Core.Tests;

/// <summary>The live viewfinder and the final pipeline share <see cref="RecipeLook"/>.</summary>
public class RecipeLookTests
{
    [Fact]
    public void Zero_intensity_is_identity_with_no_effects()
    {
        var look = RecipeLook.From(new PhotoRecipe("night800", "fisheye", "cinematic", 0f));

        Assert.Equal(Imaging.ColorMatrix.Identity.ToSkiaArray(), look.ColorMatrix4x5);
        Assert.Equal(0f, look.Vignette);
        Assert.Equal(0f, look.Grain);
        Assert.False(look.HasLensEffect);
    }

    [Fact]
    public void Mono_film_removes_colour_in_the_preview_matrix()
    {
        var look = RecipeLook.From(new PhotoRecipe("mono400", "standard", "natural", 1f));
        var (r, g, b) = look.Color.Apply(0.8f, 0.2f, 0.1f);

        Assert.Equal(r, g, 3);
        Assert.Equal(g, b, 3);
    }

    [Fact]
    public void Vignette_and_grain_scale_with_intensity_and_stay_in_range()
    {
        var full = RecipeLook.From(new PhotoRecipe("night800", "standard", "cinematic", 1f));
        var half = RecipeLook.From(new PhotoRecipe("night800", "standard", "cinematic", 0.5f));

        Assert.InRange(full.Vignette, 0f, RecipeLook.MaxVignette);
        Assert.InRange(full.Grain, 0f, 1f);
        Assert.True(half.Vignette < full.Vignette);
        Assert.Equal(full.Grain / 2f, half.Grain, 4);
    }

    [Theory]
    [InlineData("standard", false)]
    [InlineData("fisheye", true)]
    [InlineData("softfocus", true)]
    public void Lens_effects_are_flagged_for_the_viewfinder(string lensId, bool expected)
    {
        var look = RecipeLook.From(new PhotoRecipe("original", lensId, "natural", 1f));
        Assert.Equal(expected, look.HasLensEffect);
    }

    [Fact]
    public void Invalid_recipe_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => RecipeLook.From(new PhotoRecipe("nope", "standard", "natural", 1f)));
    }
}
