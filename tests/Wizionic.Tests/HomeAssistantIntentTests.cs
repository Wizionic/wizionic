using App.Shared.Services.Tools;

namespace Wizionic.Tests;

/// <summary>
/// Device intent is matched against the household's own catalog plus a control verb.
/// These lock down the data-driven rule and the editing-language guard.
/// </summary>
public class HomeAssistantIntentTests
{
    private const string Catalog =
        "  • Shopping List → todo.shopping_list (0)\n" +
        "  • Denon AVR-X1700H [Living Room] → media_player.denon_avr_x1700h (on)\n" +
        "  • Ceiling [Kitchen] → light.kitchen_ceiling (on)\n" +
        "  • hall [Hall] → light.hall_hall (off)\n" +
        "  • hall Identify [Hall] → button.hall_hall_identify (unknown)\n" +
        "  • Espresso Machine [Kitchen] → switch.espresso_machine (off)\n" +
        "  • Ceiling Theme [Kitchen] → select.kitchen_ceiling_theme (unknown)";

    [Theory]
    [InlineData("add blue cheese to the shopping list")]
    [InlineData("make the hall identify")]
    [InlineData("turn on the espresso machine")]
    [InlineData("set the ceiling theme to dream")]
    [InlineData("turn on the denon")]
    public void Catalog_names_and_verbs_make_device_intent(string message) =>
        Assert.True(ContextualRequestRouter.MessageSuggestsHomeAssistant(message, Catalog));

    [Theory]
    [InlineData("add blue cheese to the shopping list")]
    [InlineData("turn on the espresso machine")]
    [InlineData("set the ceiling theme to dream")]
    public void Without_a_catalog_only_the_keyword_list_applies(string message) =>
        Assert.False(ContextualRequestRouter.MessageSuggestsHomeAssistant(message, deviceCatalog: null));

    [Theory]
    [InlineData("isn't there just a way to mute that section?")]
    [InlineData("mute the audio track")]
    [InlineData("switch to the next clip")]
    [InlineData("set the volume keyframe on the timeline")]
    [InlineData("how do I render the sequence in kdenlive")]
    public void Editing_language_is_not_a_device_command(string message) =>
        Assert.False(ContextualRequestRouter.MessageSuggestsHomeAssistant(message, Catalog));

    [Theory]
    [InlineData("turn on the kitchen light")]
    [InlineData("please dim the kitchen light a bit")]
    [InlineData("turn the kitchen light off")]
    [InlineData("please turn the kitchen light purple")]
    [InlineData("set the living room lights to 50%")]
    public void Direct_device_phrases_still_match_without_a_catalog(string message) =>
        Assert.True(ContextualRequestRouter.MessageSuggestsHomeAssistant(message, deviceCatalog: null));

    [Theory]
    [InlineData("what is the capital of France")]
    [InlineData("explain monads in functional programming")]
    [InlineData("write a haiku about autumn")]
    [InlineData("what is the latest bitcoin price")]
    [InlineData("what is on my shopping list")]
    public void Ordinary_questions_are_not_device_intent(string message) =>
        Assert.False(ContextualRequestRouter.MessageSuggestsHomeAssistant(message, Catalog));

    [Fact]
    public void Ambiguous_media_word_needs_house_context()
    {
        Assert.False(ContextualRequestRouter.MessageSuggestsHomeAssistant("raise the volume", Catalog));
        Assert.False(ContextualRequestRouter.MessageSuggestsHomeAssistant("mute", Catalog));
        Assert.True(ContextualRequestRouter.MessageSuggestsHomeAssistant("turn up the volume", Catalog));
        Assert.True(ContextualRequestRouter.MessageSuggestsHomeAssistant("mute the tv", Catalog));
    }
}
