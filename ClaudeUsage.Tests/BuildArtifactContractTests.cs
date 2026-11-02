using System.Xml.Linq;
using Xunit;

namespace ClaudeUsage.Tests;

public sealed class BuildArtifactContractTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public void GeneratedRoots_AreExcludedFromSdkItemDiscovery()
    {
        var project = XDocument.Load(Path.Combine(Repo, "ClaudeUsage.csproj"));
        var excludes = project.Descendants("DefaultItemExcludes").Single().Value;
        foreach (var pattern in new[] { "$(DefaultItemExcludes)", "dist\\**", "publish\\**",
            "binBuildCheck\\**", "installer\\Output\\**", "**\\TestResults\\**", "ClaudeUsage-v*-win-x64.zip" })
            Assert.Contains(pattern, excludes);
    }

    [Fact]
    public void AutomaticRetention_RunsOnlyAfterAllPackageVerificationGates()
    {
        var release = File.ReadAllText(Path.Combine(Repo, "release.ps1"));
        var cleanup = release.IndexOf("& (Join-Path $Repo 'tools\\cleanup-build-artifacts.ps1') -Apply", StringComparison.Ordinal);
        Assert.True(cleanup > release.IndexOf("Good \"Zip exe FileVersion = $zipExeVer\"", StringComparison.Ordinal));
        Assert.True(cleanup > release.IndexOf("Good \"Installer FileVersion = $Version\"", StringComparison.Ordinal));
        Assert.True(cleanup > release.IndexOf("Good \"GitHub release has both assets attached\"", StringComparison.Ordinal));
        Assert.True(cleanup < release.IndexOf("Step \"8. Relaunch", StringComparison.Ordinal));
    }

    [Fact]
    public void FallbackTemporaryCleanup_FollowsHashVerifiedCopyBackAndChecksOwnership()
    {
        var release = File.ReadAllText(Path.Combine(Repo, "release.ps1"));
        var cleanup = release.IndexOf("Remove-Item -LiteralPath $tempPublish -Recurse", StringComparison.Ordinal);
        Assert.True(cleanup > release.IndexOf("Good \"Copy-back verified (SHA256 dist == temp)\"", StringComparison.Ordinal));
        Assert.Contains("(Split-Path -Parent $tempPublish) -eq $tempRoot", release);
        Assert.Contains("ClaudeUsage-publish-$Version-*", release);
        Assert.Contains("[IO.FileAttributes]::ReparsePoint", release);
    }
}
