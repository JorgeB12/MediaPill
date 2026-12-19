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

    private const string Sums =
        "ff6437142a85f60134e6533f0b480475257d2ff8fe3f05d7b3991ae0afd2e9c7  MediaPill-win-x64-portable.zip\r\n" +
        "54D4F922AE36FF85A7A804323630A2D51287CF8434C4B80887C0A1509DDBDA1F *MediaPill-win-x64-standalone.zip\r\n";

    [Fact]
    public void FindChecksum_reads_the_release_checksum_list()
    {
        Assert.Equal("ff6437142a85f60134e6533f0b480475257d2ff8fe3f05d7b3991ae0afd2e9c7",
            UpdateService.FindChecksum(Sums, "MediaPill-win-x64-portable.zip"));
        Assert.Equal("54d4f922ae36ff85a7a804323630a2d51287cf8434c4b80887c0a1509ddbda1f",
            UpdateService.FindChecksum(Sums, "MediaPill-win-x64-standalone.zip"));
    }

    [Fact]
    public void FindChecksum_returns_null_for_missing_or_malformed_entries()
    {
        Assert.Null(UpdateService.FindChecksum(Sums, "MediaPill-win-arm64.zip"));
        Assert.Null(UpdateService.FindChecksum("abc  MediaPill-win-x64-portable.zip", "MediaPill-win-x64-portable.zip"));
        Assert.Null(UpdateService.FindChecksum(string.Empty, "MediaPill-win-x64-portable.zip"));
    }

    [Fact]
    public void Picks_the_zip_matching_the_running_flavor()
    {
        Assert.Equal("MediaPill-win-x64-standalone.zip", UpdateService.AssetNameFor(selfContained: true));
        Assert.Equal("MediaPill-win-x64-portable.zip", UpdateService.AssetNameFor(selfContained: false));
    }

    [Fact]
    public void Update_without_assets_cannot_be_installed_in_place()
    {
        Assert.False(new UpdateInfo(new Version(9, 0, 0), "v9.0.0", "https://example.invalid").CanInstall);
    }
}
