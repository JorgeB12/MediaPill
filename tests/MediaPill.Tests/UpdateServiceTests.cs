using MediaPill.Services;
using Xunit;

namespace MediaPill.Tests;

public class UpdateServiceTests
{
    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.3", "1.3")]
    [InlineData("V2.0.1", "2.0.1")]
    [InlineData("v1.4.0-beta.2", "1.4.0")]
    public void ParseVersion_accepts_common_tag_formats(string tag, string expected)
    {
        Assert.Equal(Version.Parse(expected), UpdateService.ParseVersion(tag));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void ParseVersion_rejects_garbage(string? tag)
    {
        Assert.Null(UpdateService.ParseVersion(tag));
    }

    [Theory]
    [InlineData("1.1.0", "1.0.0.0", true)]
    [InlineData("1.0.1", "1.0.0.0", true)]
    [InlineData("1.0", "1.0.0.0", false)]
    [InlineData("1.0.0", "1.0.0.0", false)]
    [InlineData("0.9.9", "1.0.0.0", false)]
    [InlineData("2.0.0", "1.9.9.0", true)]
    public void IsNewer_ignores_revision_component(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsNewer(Version.Parse(candidate), Version.Parse(current)));
    }
}
