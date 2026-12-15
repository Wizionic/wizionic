using App.Core.Skills;

namespace Wizionic.Tests;

/// <summary>
/// Natural-language skill triggers: a unique, multi-word phrase match attaches the skill;
/// single words, meta questions ("how do I use the … skill"), and ambiguous matches do not.
/// </summary>
public class SkillTriggerMatcherTests
{
    private static readonly SkillTriggerInput[] Skills =
    [
        new("random-house-lights", "random-house-lights", ["party lights", "random colors", "colorful lights"]),
        new("image-to-3d-model", "image-to-3d-model", ["make it 3d", "3d model", "turn this image 3d", "glb"]),
        new("sound-design", "sound-design", ["sound effect", "sfx", "foley", "ambience"]),
        new("github-brief", "github-brief", ["github brief", "github status", "my repos"])
    ];

    [Theory]
    [InlineData("Party lights!", "random-house-lights", "party lights")]
    [InlineData("could you do some colorful lights tonight", "random-house-lights", "colorful lights")]
    [InlineData("random house lights", "random-house-lights", "random house lights")]
    [InlineData("Make it 3D please", "image-to-3d-model", "make it 3d")]
    [InlineData("turn this image 3d now", "image-to-3d-model", "turn this image 3d")]
    [InlineData("give me a github brief", "github-brief", "github brief")]
    public void Unique_multi_word_phrase_attaches_the_skill(string message, string expectedName, string expectedPhrase)
    {
        var match = SkillTriggerMatcher.Match(message, Skills);

        Assert.NotNull(match);
        Assert.Equal(expectedName, match!.Id);
        Assert.Equal(expectedPhrase, match.Phrase);
    }

    [Theory]
    [InlineData("play some sfx")]
    [InlineData("give me some inspiration")]
    [InlineData("make a glb")] // single-word trigger "glb"
    public void Single_word_triggers_do_not_route(string message) =>
        Assert.Null(SkillTriggerMatcher.Match(message, Skills));

    [Theory]
    [InlineData("how do I use the party lights skill?")]
    [InlineData("create a skill for party lights")]
    [InlineData("what skills do I have")]
    public void Messages_about_skills_are_not_triggers(string message) =>
        Assert.Null(SkillTriggerMatcher.Match(message, Skills));

    [Theory]
    [InlineData("what is the capital of France")]
    [InlineData("explain monads in functional programming")]
    [InlineData("lighthouse lights are bright")]
    [InlineData("my repo is private")]
    public void Unrelated_messages_do_not_match(string message) =>
        Assert.Null(SkillTriggerMatcher.Match(message, Skills));

    [Fact]
    public void Two_skills_claiming_the_message_is_ambiguous_and_does_not_route()
    {
        var skills = new[]
        {
            new SkillTriggerInput("a", "random-house-lights", ["party lights"]),
            new SkillTriggerInput("b", "movie-night", ["party lights"])
        };

        Assert.Null(SkillTriggerMatcher.Match("let's do party lights", skills));
    }

    [Fact]
    public void Two_matches_in_one_message_do_not_route()
    {
        Assert.Null(SkillTriggerMatcher.Match("make it 3d and add party lights", Skills));
    }

    [Fact]
    public void No_skills_returns_null()
    {
        Assert.Null(SkillTriggerMatcher.Match("party lights", Array.Empty<SkillTriggerInput>()));
        Assert.Null(SkillTriggerMatcher.Match(null, Skills));
        Assert.Null(SkillTriggerMatcher.Match("", Skills));
    }
}
