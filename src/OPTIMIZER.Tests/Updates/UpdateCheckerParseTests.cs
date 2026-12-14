using System;
using System.Text.Json;
using OPTIMIZER.Core.Updates;
using Xunit;

namespace OPTIMIZER.Tests.Updates;

/// <summary>
/// Parsing of the GitHub "latest release" response: which asset, URL, size, and digest an update uses
/// in each install mode.
/// </summary>
public class UpdateCheckerParseTests
{
    private const string AppDigest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string SetupDigest = "sha256:2222222222222222222222222222222222222222222222222222222222222222";
    private const string AppUrl = "https://github.com/HMRPriyanath/OPTIMIZER/releases/download/v3.9.0/OPTIMIZER.App.exe";
    private const string SetupUrl = "https://github.com/HMRPriyanath/OPTIMIZER/releases/download/v3.9.0/OPTIMIZER-Setup.exe";
    private const string ZipballUrl = "https://api.github.com/repos/HMRPriyanath/OPTIMIZER/zipball/v3.9.0";

    private static readonly Version Current = new(3, 8, 8, 0);

    private static object AppAsset => new
    {
        name = "OPTIMIZER.App.exe",
        browser_download_url = AppUrl,
        size = 290_000_000L,
        digest = AppDigest
    };

    private static object SetupAsset => new
    {
        name = "OPTIMIZER-Setup.exe",
        browser_download_url = SetupUrl,
        size = 70_000_000L,
        digest = SetupDigest
    };

    private static string Release(string tag, params object[] assets) => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        html_url = $"https://github.com/HMRPriyanath/OPTIMIZER/releases/tag/{tag}",
        body = "notes",
        zipball_url = ZipballUrl,
        assets
    });

    [Fact]
    public void Installed_SelectsInstallerWithItsOwnSizeAndDigest()
    {
        var info = UpdateChecker.ParseRelease(Release("v3.9.0", AppAsset, SetupAsset), Current, InstallMode.Installed);

        Assert.NotNull(info);
        Assert.Equal(SetupUrl, info!.DownloadUrl);
        Assert.Equal(70_000_000L, info.DownloadSize);
        Assert.Equal(SetupDigest, info.ExpectedSha256);
        Assert.Equal("OPTIMIZER-Setup.exe", info.AssetName);
        Assert.Equal(InstallMode.Installed, info.Mode);
        Assert.Equal("3.9.0", info.LatestVersion);
    }

    [Fact]
    public void Portable_SelectsInstallerWithItsOwnSizeAndDigest()
    {
        var info = UpdateChecker.ParseRelease(Release("v3.9.0", AppAsset, SetupAsset), Current, InstallMode.Portable);

        Assert.NotNull(info);
        Assert.Equal(SetupUrl, info!.DownloadUrl);
        Assert.Equal(70_000_000L, info.DownloadSize);
        Assert.Equal(SetupDigest, info.ExpectedSha256);
        Assert.Equal("OPTIMIZER-Setup.exe", info.AssetName);
        Assert.Equal(InstallMode.Portable, info.Mode);
    }

    [Fact]
    public void Installed_WithoutInstallerAsset_HasNoDownloadAndNoZipballFallback()
    {
        var info = UpdateChecker.ParseRelease(Release("v3.9.0", AppAsset), Current, InstallMode.Installed);

        Assert.NotNull(info);
        Assert.Null(info!.DownloadUrl);
        Assert.Null(info.ExpectedSha256);
        Assert.Null(info.AssetName);
        Assert.Equal("https://github.com/HMRPriyanath/OPTIMIZER/releases/tag/v3.9.0", info.ReleaseUrl);
    }

    [Fact]
    public void Portable_WithoutInstallerAsset_HasNoDownloadAndNoZipballFallback()
    {
        var info = UpdateChecker.ParseRelease(Release("v3.9.0", AppAsset), Current, InstallMode.Portable);

        Assert.NotNull(info);
        Assert.Null(info!.DownloadUrl);
        Assert.Null(info.ExpectedSha256);
        Assert.Null(info.AssetName);
        Assert.Equal("https://github.com/HMRPriyanath/OPTIMIZER/releases/tag/v3.9.0", info.ReleaseUrl);
    }

    [Theory]
    [InlineData("v3.8.8")]
    [InlineData("v3.8.7")]
    public void NotNewer_ReturnsNull(string tag)
    {
        Assert.Null(UpdateChecker.ParseRelease(Release(tag, AppAsset, SetupAsset), Current, InstallMode.Installed));
    }

    [Fact]
    public void IncludeCurrent_SameVersion_ReturnsItsInstaller()
    {
        // A portable copy installing OPTIMIZER needs the installer of its own version.
        var info = UpdateChecker.ParseRelease(Release("v3.8.8", AppAsset, SetupAsset), Current, InstallMode.Portable, includeCurrent: true);

        Assert.NotNull(info);
        Assert.Equal("OPTIMIZER-Setup.exe", info!.AssetName);
        Assert.Equal(InstallMode.Portable, info.Mode);
    }

    [Fact]
    public void IncludeCurrent_OlderRelease_ReturnsNull()
    {
        Assert.Null(UpdateChecker.ParseRelease(Release("v3.8.7", AppAsset, SetupAsset), Current, InstallMode.Portable, includeCurrent: true));
    }

    [Fact]
    public void InstallerUrlOutsideGitHub_IsDropped()
    {
        var foreign = new
        {
            name = "OPTIMIZER-Setup.exe",
            browser_download_url = "https://example.com/OPTIMIZER-Setup.exe",
            size = 1L,
            digest = SetupDigest
        };

        var info = UpdateChecker.ParseRelease(Release("v3.9.0", foreign), Current, InstallMode.Installed);

        Assert.NotNull(info);
        Assert.Null(info!.DownloadUrl);
        Assert.Null(info.ExpectedSha256);
        Assert.Null(info.AssetName);
    }
}
