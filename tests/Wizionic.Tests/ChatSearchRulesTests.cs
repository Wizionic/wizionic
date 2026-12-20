using App.Core.Storage;

namespace Wizionic.Tests;

public class ChatSearchRulesTests
{
    [Fact]
    public void Tokenizes_in_lowercase_and_ignores_short_words()
    {
        var tokens = ChatSearchRules.Tokenize("Find the SQLite vacuum in it, please!");

        Assert.Contains("find", tokens);
        Assert.Contains("the", tokens);
        Assert.Contains("sqlite", tokens);
        Assert.Contains("vacuum", tokens);
        Assert.Contains("please", tokens);
        Assert.DoesNotContain("in", tokens);
        Assert.DoesNotContain("it", tokens);
    }

    [Fact]
    public void Titles_outscore_body_only_matches()
    {
        var tokens = ChatSearchRules.Tokenize("vacation plans");

        var titleMatch = ChatSearchRules.Score("Vacation plans", "", tokens);
        var bodyMatch = ChatSearchRules.Score("Chat", "Our vacation plans are ready", tokens);
        var noMatch = ChatSearchRules.Score("Chat", "Nothing relevant here", tokens);

        Assert.True(titleMatch > bodyMatch);
        Assert.True(bodyMatch > 0);
        Assert.Equal(0, noMatch);
    }

    [Fact]
    public void Snippets_center_around_the_match_and_add_ellipses()
    {
        var plain = new string('a', 80) + " needle in the middle " + new string('b', 80);
        var snippet = ChatSearchRules.Snippet(plain, "needle", 60);

        Assert.Contains("needle", snippet);
        Assert.StartsWith("…", snippet);
        Assert.EndsWith("…", snippet);
    }

    [Fact]
    public void Only_visible_user_and_assistant_messages_are_searched()
    {
        var user = new ChatMessage(Role: "user", Content: "remember the milk");
        var deleted = user with { DeletedAt = DateTime.UtcNow };
        var system = new ChatMessage(Role: "system", Content: "hidden prompt");

        Assert.True(ChatSearchRules.IsSearchableMessage(user));
        Assert.False(ChatSearchRules.IsSearchableMessage(deleted));
        Assert.False(ChatSearchRules.IsSearchableMessage(system));
    }
}
