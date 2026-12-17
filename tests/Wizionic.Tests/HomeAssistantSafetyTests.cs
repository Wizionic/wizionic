using App.Core.SmartHome;

namespace Wizionic.Tests;

/// <summary>
/// High-risk Home Assistant gates: the user's own message must ask for a lock, garage,
/// alarm, or extreme climate setpoint (or answer yes). Ordinary phrases stay ungated.
/// </summary>
public class HomeAssistantSafetyTests
{
    [Theory]
    [InlineData("lock", "lock", HaRiskKind.Lock)]
    [InlineData("lock", "unlock", HaRiskKind.Lock)]
    [InlineData("lock", "open", HaRiskKind.Lock)]
    [InlineData("alarm_control_panel", "alarm_arm_away", HaRiskKind.Alarm)]
    [InlineData("alarm_control_panel", "alarm_disarm", HaRiskKind.Alarm)]
    [InlineData("alarm_control_panel", "trigger", HaRiskKind.Alarm)]
    public void Lock_and_alarm_services_are_high_risk(string domain, string service, HaRiskKind expected) =>
        Assert.Equal(expected, HomeAssistantSafety.RiskFor(domain, service));

    [Theory]
    [InlineData("cover", "open_cover", false, HaRiskKind.None)]
    [InlineData("cover", "close_cover", false, HaRiskKind.None)]
    [InlineData("cover", "open_cover", true, HaRiskKind.GarageCover)]
    [InlineData("cover", "close_cover", true, HaRiskKind.GarageCover)]
    [InlineData("cover", "set_cover_position", true, HaRiskKind.GarageCover)]
    public void Only_garage_covers_are_gated(string domain, string service, bool isGarage, HaRiskKind expected) =>
        Assert.Equal(expected, HomeAssistantSafety.RiskFor(domain, service, coverIsGarage: isGarage));

    [Theory]
    [InlineData("light", "turn_on")]
    [InlineData("media_player", "volume_set")]
    [InlineData("climate", "set_temperature")]
    [InlineData("lock", "open_cover")]
    [InlineData("scene", "turn_on")]
    public void Ordinary_domains_are_never_gated(string domain, string service) =>
        Assert.Equal(HaRiskKind.None, HomeAssistantSafety.RiskFor(domain, service));

    [Theory]
    [InlineData(70, "°F", false)]
    [InlineData(22, "°C", false)]
    [InlineData(30, "°F", true)]
    [InlineData(100, "°F", true)]
    [InlineData(0, "°C", true)]
    [InlineData(40, "°C", true)]
    [InlineData(30, null, false)] // unknown unit: never gate
    public void Only_extreme_climate_setpoints_are_gated(double value, string? unit, bool extreme) =>
        Assert.Equal(extreme, HomeAssistantSafety.IsExtremeClimate(value, unit));

    [Theory]
    [InlineData(HaRiskKind.Lock, "please lock the front door", true)]
    [InlineData(HaRiskKind.Lock, "unlock the back door", true)]
    [InlineData(HaRiskKind.Lock, "make the house secure", true)]
    [InlineData(HaRiskKind.Lock, "turn off the kitchen light", false)]
    [InlineData(HaRiskKind.Lock, "I'm leaving for work", false)]
    [InlineData(HaRiskKind.Alarm, "arm the alarm", true)]
    [InlineData(HaRiskKind.Alarm, "disarm the security system", true)]
    [InlineData(HaRiskKind.Alarm, "set a reminder for 7", false)]
    [InlineData(HaRiskKind.GarageCover, "open the garage", true)]
    [InlineData(HaRiskKind.GarageCover, "close the blinds", false)]
    [InlineData(HaRiskKind.GarageCover, "it is hot in here", false)]
    [InlineData(HaRiskKind.ExtremeClimate, "set the thermostat to 40", true)]
    [InlineData(HaRiskKind.ExtremeClimate, "it is freezing in here", false)]
    public void The_users_own_words_authorize_the_action(HaRiskKind kind, string message, bool expected) =>
        Assert.Equal(expected, HomeAssistantSafety.UserAuthorized(kind, message));

    [Theory]
    [InlineData("yes")]
    [InlineData("yes please")]
    [InlineData("do it")]
    [InlineData("go ahead")]
    public void A_short_yes_after_the_model_asked_authorizes(string message) =>
        Assert.True(HomeAssistantSafety.UserAuthorized(HaRiskKind.Lock, message));

    [Fact]
    public void A_long_message_containing_yes_is_not_a_blanket_affirmative() =>
        Assert.False(HomeAssistantSafety.UserAuthorized(
            HaRiskKind.Lock,
            "yes I was reading about how locks work in old houses and wanted to know more about them"));

    [Fact]
    public void An_explicit_extreme_number_authorizes_climate() =>
        Assert.True(HomeAssistantSafety.UserAuthorized(HaRiskKind.ExtremeClimate, "set it to 40", requestedValue: 40));

    [Fact]
    public void A_different_number_does_not_authorize_climate() =>
        Assert.False(HomeAssistantSafety.UserAuthorized(HaRiskKind.ExtremeClimate, "set it to 72", requestedValue: 40));

    [Fact]
    public void None_is_always_authorized() =>
        Assert.True(HomeAssistantSafety.UserAuthorized(HaRiskKind.None, null));

    [Fact]
    public void Empty_message_is_not_authorized() =>
        Assert.False(HomeAssistantSafety.UserAuthorized(HaRiskKind.Lock, null));

    [Fact]
    public void Gate_message_asks_the_model_to_confirm() =>
        Assert.Contains("explicit request", HomeAssistantSafety.GateMessage(HaRiskKind.Lock, "lock.front_door"), StringComparison.OrdinalIgnoreCase);
}
