using App.Core.SmartHome;

namespace Wizionic.Tests;

/// <summary>
/// Colour mapping for ControlLight: vivid colours are RGB, white tones are a colour
/// temperature (RGB white renders warm on LIFX), and unknown words are not invented.
/// </summary>
public class HomeAssistantLightColorTests
{
    [Theory]
    [InlineData("white", 4000)]
    [InlineData("soft white", 3200)]
    [InlineData("warm white", 2700)]
    [InlineData("cool white", 5000)]
    [InlineData("daylight", 5500)]
    public void White_tones_go_out_as_a_colour_temperature(string color, int kelvin)
    {
        var resolved = HomeAssistantLightColor.Resolve(color, colorTempKelvin: null);

        Assert.NotNull(resolved);
        Assert.Equal(kelvin, resolved!.ColorTempKelvin);
        Assert.Null(resolved.RgbColor);
        Assert.Null(resolved.ColorName);
    }

    [Theory]
    [InlineData("purple", 128, 0, 255)]
    [InlineData("violet", 128, 0, 255)]
    [InlineData("orange", 255, 165, 0)]
    [InlineData("#8000FF", 128, 0, 255)]
    [InlineData("#f00", 255, 0, 0)]
    public void Vivid_colours_stay_rgb(string color, int r, int g, int b)
    {
        var resolved = HomeAssistantLightColor.Resolve(color, colorTempKelvin: null);

        Assert.NotNull(resolved);
        Assert.Equal(new[] { r, g, b }, resolved!.RgbColor);
        Assert.Null(resolved.ColorTempKelvin);
    }

    [Fact]
    public void Explicit_kelvin_wins_over_a_colour()
    {
        var resolved = HomeAssistantLightColor.Resolve("purple", 3000);

        Assert.Equal(3000, resolved!.ColorTempKelvin);
        Assert.Null(resolved.RgbColor);
    }

    [Theory]
    [InlineData(500, 1500)]
    [InlineData(12000, 9000)]
    [InlineData(4000, 4000)]
    public void Kelvin_is_clamped_to_a_sane_range(int requested, int expected) =>
        Assert.Equal(expected, HomeAssistantLightColor.Resolve(null, requested)!.ColorTempKelvin);

    [Fact]
    public void Nothing_requested_returns_null()
    {
        Assert.Null(HomeAssistantLightColor.Resolve(null, null));
        Assert.Null(HomeAssistantLightColor.Resolve("   ", null));
    }

    [Fact]
    public void Unknown_colour_word_is_not_sent()
    {
        Assert.Null(HomeAssistantLightColor.Resolve("ultraviolet-ish", null));
    }

    [Fact]
    public void Apply_writes_exactly_one_colour_key()
    {
        var data = new Dictionary<string, object?> { ["entity_id"] = "light.kitchen" };

        HomeAssistantLightColor.Apply(HomeAssistantLightColor.Resolve("purple", null)!, data);
        Assert.Equal(new[] { 128, 0, 255 }, Assert.IsType<int[]>(data["rgb_color"]));
        Assert.False(data.ContainsKey("color_temp_kelvin"));
        Assert.False(data.ContainsKey("color_name"));

        var data2 = new Dictionary<string, object?> { ["entity_id"] = "light.kitchen" };
        HomeAssistantLightColor.Apply(HomeAssistantLightColor.Resolve("white", null)!, data2);
        Assert.Equal(4000, data2["color_temp_kelvin"]);
        Assert.False(data2.ContainsKey("rgb_color"));
    }
}
