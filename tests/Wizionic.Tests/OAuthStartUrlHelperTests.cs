using System.Net;
using App.Core.Connectors;

namespace Wizionic.Tests;

public class OAuthStartUrlHelperTests
{
    [Theory]
    [InlineData("https://wizionic.com/api/oauth/github/start?connector=github")]
    [InlineData("http://localhost:5150/api/oauth/github/start/")]
    [InlineData("https://wizionic.com/API/OAUTH/GITHUB/START")]
    public void IsStartUrl_matches_only_the_oauth_start_endpoint(string url)
    {
        Assert.True(OAuthStartUrlHelper.IsStartUrl(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a url")]
    [InlineData("https://wizionic.com/api/oauth/github/callback")]
    [InlineData("https://wizionic.com/api/oauth/done")]
    [InlineData("https://wizionic.com/api/oauth/github/start/extra")]
    [InlineData("https://example.com/api/other/github/start")]
    public void IsStartUrl_rejects_other_urls(string? url)
    {
        Assert.False(OAuthStartUrlHelper.IsStartUrl(url));
    }

    [Fact]
    public void ResolveAuthorizationUrl_accepts_the_provider_redirect()
    {
        var result = OAuthStartUrlHelper.ResolveAuthorizationUrl(
            "https://wizionic.com/api/oauth/github/start",
            "https://github.com/login/oauth/authorize?client_id=abc&state=xyz");

        Assert.Equal(
            "https://github.com/login/oauth/authorize?client_id=abc&state=xyz",
            result);
    }

    [Fact]
    public void ResolveAuthorizationUrl_resolves_a_relative_redirect()
    {
        var result = OAuthStartUrlHelper.ResolveAuthorizationUrl(
            "https://wizionic.com/api/oauth/github/start",
            "/login/oauth/authorize?state=xyz");

        Assert.Equal("https://wizionic.com/login/oauth/authorize?state=xyz", result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://github.com/login/oauth/authorize")]
    [InlineData("not a url")]
    public void ResolveAuthorizationUrl_rejects_missing_or_insecure_destinations(string? location)
    {
        Assert.Null(OAuthStartUrlHelper.ResolveAuthorizationUrl(
            "https://wizionic.com/api/oauth/github/start", location));
    }

    [Fact]
    public void GetErrorMessage_explains_an_expired_session()
    {
        var message = OAuthStartUrlHelper.GetErrorMessage(HttpStatusCode.Unauthorized, "");

        Assert.Contains("Sign in again", message);
    }

    [Fact]
    public void GetErrorMessage_uses_the_server_json_message()
    {
        var message = OAuthStartUrlHelper.GetErrorMessage(
            HttpStatusCode.BadRequest, "{\"message\":\"OAuth provider is not configured.\"}");

        Assert.Equal("Could not start OAuth: OAuth provider is not configured.", message);
    }

    [Fact]
    public void GetErrorMessage_ignores_non_json_error_bodies()
    {
        var message = OAuthStartUrlHelper.GetErrorMessage(HttpStatusCode.InternalServerError, "<html>error</html>");

        Assert.Equal("Could not start OAuth (HTTP 500).", message);
    }
}
