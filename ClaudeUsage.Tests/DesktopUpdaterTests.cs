using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClaudeUsage.Services;
using Xunit;

namespace ClaudeUsage.Tests;

public sealed class DesktopUpdaterTests : IDisposable
{
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("synthetic installer bytes, never executable");
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Payload));
    private const string Url = "https://github.com/DabbleLabs-UK/claude-usage-desktop/releases/download/v0.9.0/ClaudeUsage-Setup-0.9.0.exe";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ClaudeUsage-updater-tests-" + Guid.NewGuid().ToString("N"));

    private static byte[] Metadata(string tag = "v0.9.0", string url = Url, string? digest = null,
        long? size = null, bool prerelease = false, bool draft = false, string state = "uploaded", int copies = 1)
    {
        var asset = new { name = "ClaudeUsage-Setup-0.9.0.exe", browser_download_url = url,
            digest = digest ?? "sha256:" + Hash, size = size ?? Payload.Length, state };
        return JsonSerializer.SerializeToUtf8Bytes(new { tag_name = tag, draft, prerelease,
            assets = Enumerable.Repeat(asset, copies).ToArray() });
    }

    [Fact]
    public void ReleasePolicy_AcceptsOnlyExactNewStableInstaller()
    {
        var release = UpdateRelease.Parse(Metadata(), new Version(0, 8, 0));
        Assert.NotNull(release);
        Assert.Equal("0.9.0", release.Version);
        Assert.Equal(Hash, release.Sha256);
        Assert.Null(UpdateRelease.Parse(Metadata(), new Version(0, 9, 0, 0)));
        Assert.Null(UpdateRelease.Parse(Metadata(), new Version(1, 0, 0)));
        Assert.Null(UpdateRelease.Parse(Metadata(prerelease: true), new Version(0, 8, 0)));
        Assert.Null(UpdateRelease.Parse(Metadata(draft: true), new Version(0, 8, 0)));
    }

    [Theory]
    [InlineData("http://github.com/DabbleLabs-UK/claude-usage-desktop/releases/download/v0.9.0/ClaudeUsage-Setup-0.9.0.exe")]
    [InlineData("https://github.com.evil.test/DabbleLabs-UK/claude-usage-desktop/releases/download/v0.9.0/ClaudeUsage-Setup-0.9.0.exe")]
    [InlineData("https://github.com/another/repo/releases/download/v0.9.0/ClaudeUsage-Setup-0.9.0.exe")]
    [InlineData(Url + "?different=1")]
    [InlineData(Url + "#fragment")]
    [InlineData("https://user@github.com/DabbleLabs-UK/claude-usage-desktop/releases/download/v0.9.0/ClaudeUsage-Setup-0.9.0.exe")]
    [InlineData("https://github.com:444/DabbleLabs-UK/claude-usage-desktop/releases/download/v0.9.0/ClaudeUsage-Setup-0.9.0.exe")]
    public void ReleasePolicy_RejectsUntrustedAssetUrl(string url) =>
        Assert.Throws<InvalidDataException>(() => UpdateRelease.Parse(Metadata(url: url), new Version(0, 8, 0)));

    [Theory]
    [InlineData("v0.09.0")]
    [InlineData("v0.9.0-beta")]
    [InlineData("v0.9.0.1")]
    [InlineData("0.9.0")]
    public void ReleasePolicy_RejectsMalformedVersion(string tag) =>
        Assert.Throws<InvalidDataException>(() => UpdateRelease.Parse(Metadata(tag: tag), new Version(0, 8, 0)));

    [Fact]
    public void ReleasePolicy_RejectsMissingDigestAmbiguousAssetAndInvalidSizes()
    {
        foreach (var metadata in new[] { Metadata(digest: ""), Metadata(digest: "md5:" + Hash),
            Metadata(size: 0), Metadata(size: UpdateRelease.MaximumInstallerBytes + 1),
            Metadata(copies: 0), Metadata(copies: 2), Metadata(state: "new") })
            Assert.Throws<InvalidDataException>(() => UpdateRelease.Parse(metadata, new Version(0, 8, 0)));
        var duplicateTag = Encoding.UTF8.GetString(Metadata()).Replace("\"tag_name\":\"v0.9.0\"", "\"tag_name\":\"v0.9.0\",\"tag_name\":\"v9.0.0\"");
        Assert.Throws<InvalidDataException>(() => UpdateRelease.Parse(Encoding.UTF8.GetBytes(duplicateTag), new Version(0, 8, 0)));
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/path?signature=opaque", true)]
    [InlineData("https://objects.githubusercontent.com/path", true)]
    [InlineData("http://objects.githubusercontent.com/path", false)]
    [InlineData("https://release-assets.githubusercontent.com.evil.test/path", false)]
    [InlineData("https://user@objects.githubusercontent.com/path", false)]
    [InlineData("https://objects.githubusercontent.com:444/path", false)]
    [InlineData("https://objects.githubusercontent.com/path#fragment", false)]
    public void RedirectPolicy_IsHttpsAndExactHostOnly(string url, bool expected) =>
        Assert.Equal(expected, UpdateRelease.IsAllowedDownloadRedirect(new Uri(url)));

    private DesktopUpdater Create(FakeHandler handler, bool installed = true,
        Func<string, string, bool>? verifier = null, TimeProvider? clock = null) =>
        new(new Version(0, 8, 0), installed, handler, _directory, verifier ?? ((_, _) => true), clock);

    [Fact]
    public async Task Download_VerifiesAndReusesCacheWithoutCollectingAnythingElse()
    {
        var handler = new FakeHandler();
        using (var updater = Create(handler))
        {
            await updater.CheckAsync();
            Assert.Equal("ready", updater.Current.Status);
            var ready = await updater.GetReadyUpdateAsync();
            Assert.Equal(Payload, await File.ReadAllBytesAsync(ready.InstallerPath));
            Assert.Equal(Hash, ready.Sha256);
            Assert.Equal(2, handler.Requests.Count);
            Assert.All(handler.Requests, uri => Assert.StartsWith("https://", uri));
            Assert.Single(Directory.GetFiles(_directory));
        }
        var secondHandler = new FakeHandler();
        using var second = Create(secondHandler);
        await second.CheckAsync();
        Assert.Equal("ready", second.Current.Status);
        Assert.Single(secondHandler.Requests);
    }

    [Fact]
    public async Task ReadyFile_IsReverifiedImmediatelyBeforeInstallation()
    {
        using var updater = Create(new FakeHandler());
        await updater.CheckAsync();
        var ready = await updater.GetReadyUpdateAsync();
        await File.WriteAllBytesAsync(ready.InstallerPath, Enumerable.Repeat((byte)'x', Payload.Length).ToArray());
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.GetReadyUpdateAsync());
        Assert.Equal("error", updater.Current.Status);
        Assert.Equal("0.9.0", updater.Current.Version);
        Assert.DoesNotContain(_directory, updater.Current.Message);
    }

    [Fact]
    public async Task ReadyVerificationReadFailure_ClearsReadyState()
    {
        var reject = false;
        using var updater = Create(new FakeHandler(), verifier: (_, _) => reject ? throw new IOException("synthetic private path") : true);
        await updater.CheckAsync();
        Assert.Equal("ready", updater.Current.Status);
        reject = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.GetReadyUpdateAsync());
        Assert.Equal("error", updater.Current.Status);
        Assert.DoesNotContain("synthetic", updater.Current.Message);
    }

    [Fact]
    public async Task MetadataRedirect_IsNeverFollowed()
    {
        var handler = new FakeHandler { MetadataRedirect = true };
        using var updater = Create(handler);
        await updater.CheckAsync();
        Assert.Equal("error", updater.Current.Status);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("version")]
    [InlineData("length-header")]
    public async Task InvalidInstaller_NeverBecomesReadyAndPartialIsRemoved(string failure)
    {
        var handler = new FakeHandler
        {
            Asset = failure switch
            {
                "hash" => Enumerable.Repeat((byte)'x', Payload.Length).ToArray(),
                "short" => Payload[..^1],
                "long" => Payload.Concat(new byte[] { 1 }).ToArray(),
                _ => Payload,
            },
            ContentLength = failure == "length-header" ? Payload.Length + 1 : null,
        };
        using var updater = Create(handler, verifier: (_, _) => failure != "version");
        await updater.CheckAsync();
        Assert.Equal("error", updater.Current.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.GetReadyUpdateAsync());
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task PortableInstallation_OffersManualReleaseWithoutDownloading()
    {
        var handler = new FakeHandler();
        using var updater = Create(handler, installed: false);
        await updater.CheckAsync();
        Assert.Equal("manual", updater.Current.Status);
        Assert.Equal(UpdateRelease.ReleasesPage, updater.Current.ReleaseUrl);
        Assert.Single(handler.Requests);
        Assert.False(Directory.Exists(_directory));
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.GetReadyUpdateAsync());
    }

    [Fact]
    public async Task ConcurrentChecks_AreSingleFlightAndRateLimited()
    {
        var handler = new FakeHandler();
        using var updater = Create(handler);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => updater.CheckAsync()));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("ready", updater.Current.Status);
    }

    [Fact]
    public async Task UnchangedOrOlderRelease_DoesNotDownload()
    {
        var handler = new FakeHandler { Json = Metadata(tag: "v0.7.0") };
        using var updater = Create(handler);
        await updater.CheckAsync();
        Assert.Equal("idle", updater.Current.Status);
        Assert.Single(handler.Requests);
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task Redirects_AreBoundedAndUntrustedTargetsAreNeverRequested()
    {
        var handler = new FakeHandler { Redirect = new Uri("https://evil.test/installer.exe") };
        using var updater = Create(handler);
        await updater.CheckAsync();
        Assert.Equal("error", updater.Current.Status);
        Assert.Equal(2, handler.Requests.Count);
        Assert.DoesNotContain(handler.Requests, url => url.Contains("evil.test", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TrustedCdnRedirect_IsFollowedAndVerified()
    {
        var handler = new FakeHandler { Redirect = new Uri("https://release-assets.githubusercontent.com/signed/file?token=opaque") };
        using var updater = Create(handler);
        await updater.CheckAsync();
        Assert.Equal("ready", updater.Current.Status);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task RedirectLoop_FailsAfterThreeRedirects()
    {
        var handler = new FakeHandler { Redirect = new Uri(Url) };
        using var updater = Create(handler);
        await updater.CheckAsync();
        Assert.Equal("error", updater.Current.Status);
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task InvalidMetadata_ClearsPreviouslyReadyState()
    {
        var clock = new ManualClock();
        var handler = new FakeHandler();
        using var updater = Create(handler, clock: clock);
        await updater.CheckAsync();
        Assert.Equal("ready", updater.Current.Status);
        clock.Advance(TimeSpan.FromMinutes(2));
        handler.Json = Metadata(digest: "bad");
        await updater.CheckAsync();
        Assert.Equal("error", updater.Current.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.GetReadyUpdateAsync());
    }

    [Fact]
    public async Task MetadataSizeLimit_RejectsHeaderAndActualBody()
    {
        foreach (var largeHeader in new[] { false, true })
        {
            var handler = new FakeHandler { Json = largeHeader ? Metadata() : new byte[1024 * 1024 + 1],
                MetadataLength = largeHeader ? 1024 * 1024 + 1 : null };
            using var updater = Create(handler);
            await updater.CheckAsync();
            Assert.Equal("error", updater.Current.Status);
            Assert.Single(handler.Requests);
        }
    }

    [Fact]
    public async Task CacheCleanup_PreservesUnrecognizedFilesAndDirectories()
    {
        Directory.CreateDirectory(_directory);
        var sentinel = Path.Combine(_directory, "settings.json");
        await File.WriteAllTextAsync(sentinel, "preserve");
        var nested = Path.Combine(_directory, "ClaudeUsage-Setup-0.1.0.exe");
        Directory.CreateDirectory(nested);
        var old = Path.Combine(_directory, "ClaudeUsage-Setup-0.2.0.exe");
        await File.WriteAllTextAsync(old, "old generated file");
        using var updater = Create(new FakeHandler());
        await updater.CheckAsync();
        Assert.Equal("ready", updater.Current.Status);
        Assert.Equal("preserve", await File.ReadAllTextAsync(sentinel));
        Assert.True(Directory.Exists(nested));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public async Task Cancellation_PropagatesWithoutPublishingReadyState()
    {
        var handler = new FakeHandler { WaitForCancellation = true };
        using var updater = Create(handler);
        using var stop = new CancellationTokenSource();
        var check = updater.CheckAsync(stop.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
        Assert.Equal("idle", updater.Current.Status);
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 3, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public byte[] Json { get; set; } = Metadata();
        public byte[] Asset { get; init; } = Payload;
        public long? ContentLength { get; init; }
        public long? MetadataLength { get; init; }
        public Uri? Redirect { get; init; }
        public bool WaitForCancellation { get; init; }
        public bool MetadataRedirect { get; init; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            Started.TrySetResult();
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, token);
            var metadata = url == UpdateRelease.LatestApi;
            if (metadata && MetadataRedirect)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found) { RequestMessage = request };
                redirect.Headers.Location = new Uri("https://evil.test/metadata");
                return redirect;
            }
            if (!metadata && Redirect is not null && url == Url)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found) { RequestMessage = request };
                redirect.Headers.Location = Redirect;
                return redirect;
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(metadata ? Json : Asset),
            };
            if ((metadata ? MetadataLength : ContentLength) is { } length) response.Content.Headers.ContentLength = length;
            return response;
        }
    }

    public void Dispose()
    {
        // Unique test-owned temporary tree only; no application or real cache files are used.
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
