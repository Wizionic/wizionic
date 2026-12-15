using App.Core.Tools;

namespace Wizionic.Tests;

public class ToolExposureTierTests
{
    [Theory]
    [InlineData(8192, ToolExposureTier.Tight)]
    [InlineData(16384, ToolExposureTier.Tight)]
    [InlineData(32767, ToolExposureTier.Tight)]
    [InlineData(32768, ToolExposureTier.Roomy)]
    [InlineData(1_048_576, ToolExposureTier.Roomy)]
    public void Tier_follows_the_context_window(int contextSize, ToolExposureTier expected) =>
        Assert.Equal(expected, ToolExposureTierPolicy.ForContext(contextSize));

    [Theory]
    [InlineData(8192, "8k")]
    [InlineData(131072, "128k")]
    [InlineData(1_048_576, "1M")]
    public void Context_label_is_compact(int contextSize, string expected) =>
        Assert.Equal(expected, ToolExposureTierPolicy.FormatContext(contextSize));
}
