using App.Core.Lemonade;

namespace Wizionic.Tests;

public class LemonadeBaseUrlTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsConfigured_is_false_when_blank(string? url)
    {
        Assert.False(LemonadeModelCatalogResolver.IsConfigured(url));
    }

    [Theory]
    [InlineData("http://localhost:13305")]
    [InlineData("http://192.168.1.20:13305/")]
    [InlineData("localhost:13305")]
    public void IsConfigured_is_true_for_a_url(string url)
    {
        Assert.True(LemonadeModelCatalogResolver.IsConfigured(url));
    }

    [Theory]
    [InlineData("http://http:bg5.local:1335")]
    [InlineData("http://localhost:notaport")]
    [InlineData("not a url")]
    public void IsConfigured_is_false_for_a_malformed_url(string url)
    {
        Assert.False(LemonadeModelCatalogResolver.IsConfigured(url));
        Assert.False(LemonadeModelCatalogResolver.IsValidBaseUrl(
            LemonadeModelCatalogResolver.NormalizeBaseUrl(url)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NormalizeOptionalBaseUrl_keeps_blank_blank(string? url)
    {
        Assert.Equal("", LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl(url));
    }

    [Theory]
    [InlineData("http://http:bg5.local:1335")]
    [InlineData("http://localhost:notaport")]
    public void NormalizeOptionalBaseUrl_treats_malformed_url_as_unconfigured(string url)
    {
        Assert.Equal("", LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl(url));
    }

    [Fact]
    public void NormalizeBaseUrl_repairs_a_scheme_missing_its_slashes()
    {
        Assert.Equal("http://bg5.local:1335",
            LemonadeModelCatalogResolver.NormalizeBaseUrl("http:bg5.local:1335"));
        Assert.Equal("https://bg5.local:13305",
            LemonadeModelCatalogResolver.NormalizeBaseUrl("https:/bg5.local:13305"));
    }

    [Fact]
    public void NormalizeOptionalBaseUrl_normalizes_non_blank_like_the_default_path()
    {
        Assert.Equal("http://localhost:13305",
            LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl("localhost:13305/"));
        Assert.Equal("http://192.168.1.20:13305",
            LemonadeModelCatalogResolver.NormalizeOptionalBaseUrl("http://192.168.1.20:13305/v1"));
    }

    [Fact]
    public void NormalizeBaseUrl_still_falls_back_to_default_for_blank()
    {
        Assert.Equal("http://localhost:13305", LemonadeModelCatalogResolver.NormalizeBaseUrl(""));
    }

    [Fact]
    public void RequireBaseUrl_throws_a_clear_error_when_blank()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => LemonadeModelCatalogResolver.RequireBaseUrl("   "));
        Assert.Contains("not configured", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RequireBaseUrl_throws_a_clear_error_when_malformed()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => LemonadeModelCatalogResolver.RequireBaseUrl("http://http:bg5.local:1335"));
        Assert.Contains("not valid", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RequireBaseUrl_returns_normalized_origin_when_configured()
    {
        Assert.Equal("http://192.168.1.20:13305",
            LemonadeModelCatalogResolver.RequireBaseUrl("http://192.168.1.20:13305/v1/"));
    }

    [Theory]
    [InlineData("http://localhost:13305", "secret")]
    [InlineData("localhost:13305", "secret")]
    [InlineData("http://127.0.0.1:13305", "secret")]
    [InlineData("http://[::1]:13305", "secret")]
    [InlineData("https://192.168.1.20:13305", "secret")]
    [InlineData("http://192.168.1.20:13305", "")]
    [InlineData("http://192.168.1.20:13305", null)]
    public void ApiKeyTransport_allows_https_loopback_or_keyless_http(string url, string? apiKey)
    {
        Assert.True(LemonadeModelCatalogResolver.TryValidateApiKeyTransport(url, apiKey, out var error));
        Assert.Equal("", error);
    }

    [Theory]
    [InlineData("http://192.168.1.20:13305", "secret")]
    [InlineData("http://bg5.local:13305", "secret")]
    [InlineData("192.168.1.20:13305", "secret")]
    [InlineData("http://localhost.example.com:13305", "secret")]
    public void ApiKeyTransport_rejects_cleartext_remote_http(string url, string apiKey)
    {
        Assert.False(LemonadeModelCatalogResolver.TryValidateApiKeyTransport(url, apiKey, out var error));
        Assert.Contains("HTTPS", error);
    }

    [Fact]
    public void CreateRequest_refuses_a_key_over_remote_http()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            LemonadeModelCatalogResolver.CreateRequest(
                HttpMethod.Get, "http://192.168.1.20:13305/v1/models", "secret"));
        Assert.Contains("HTTPS", ex.Message);
    }

    [Fact]
    public void CreateRequest_sends_a_bearer_key_over_https_or_loopback()
    {
        using var remote = LemonadeModelCatalogResolver.CreateRequest(
            HttpMethod.Get, "https://192.168.1.20:13305/v1/models", " secret ");
        Assert.Equal("Bearer secret", Assert.Single(remote.Headers.GetValues("Authorization")));

        using var local = LemonadeModelCatalogResolver.CreateRequest(
            HttpMethod.Get, "http://localhost:13305/v1/models", "secret");
        Assert.Equal("Bearer secret", Assert.Single(local.Headers.GetValues("Authorization")));
    }

    [Fact]
    public void CreateRequest_allows_keyless_remote_http_without_an_authorization_header()
    {
        using var req = LemonadeModelCatalogResolver.CreateRequest(
            HttpMethod.Get, "http://192.168.1.20:13305/v1/models", null);
        Assert.False(req.Headers.Contains("Authorization"));
    }
}
