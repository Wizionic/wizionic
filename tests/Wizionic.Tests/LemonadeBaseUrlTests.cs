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
}
