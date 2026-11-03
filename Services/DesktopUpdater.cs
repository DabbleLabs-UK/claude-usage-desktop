using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ClaudeUsage.Services;

// Owned by the desktop App, never the provider host or relay. This downloads only; installation
// requires an explicit native desktop action and is handled separately after re-verification.
public sealed class DesktopUpdater : IDisposable
{
    private const int MaximumMetadataBytes = 1024 * 1024;
    private readonly Version _currentVersion;
    private readonly bool _canInstall;
    private readonly HttpClient _http;
    private readonly string _cacheDirectory;
    private readonly Func<string, string, bool> _verifyFileVersion;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _startLock = new();
    private Task? _background;
    private DateTimeOffset? _lastCheck;
    private UpdateRelease? _ready;
    private volatile DesktopUpdateState _state = new("idle", null, null, "");
    private bool _disposed;

    public DesktopUpdater(Version currentVersion, bool canInstall, HttpMessageHandler? handler = null,
        string? cacheDirectory = null, Func<string, string, bool>? verifyFileVersion = null,
        TimeProvider? timeProvider = null)
    {
        _currentVersion = currentVersion;
        _canInstall = canInstall;
        _cacheDirectory = Path.GetFullPath(cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeUsage", "updates"));
        _verifyFileVersion = verifyFileVersion ?? VerifyExecutableVersion;
        _clock = timeProvider ?? TimeProvider.System;
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
        }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"ClaudeUsage/{currentVersion.Major}.{currentVersion.Minor}.{Math.Max(0, currentVersion.Build)}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    public DesktopUpdateState Current => _state;
    public event Action<DesktopUpdateState>? StateChanged;

    public void Start()
    {
        lock (_startLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _background ??= RunAsync();
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), _clock, _stop.Token);
            while (!_stop.IsCancellationRequested)
            {
                try { await CheckAsync(_stop.Token); }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
                catch
                {
                    _ready = null;
                    SetState(new("error", null, null, "Could not check for updates. The app will check again later."));
                }
                await Task.Delay(TimeSpan.FromHours(6), _clock, _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    public async Task CheckAsync(CancellationToken token = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _gate.WaitAsync(linked.Token);
        string? attemptedVersion = null;
        try
        {
            if (_lastCheck is { } previous && _clock.GetUtcNow() - previous < TimeSpan.FromMinutes(1)) return;
            _lastCheck = _clock.GetUtcNow();
            _ready = null;
            SetState(new("checking", null, null, "Checking for updates..."));
            byte[] metadata;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(linked.Token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                using var response = await _http.GetAsync(UpdateRelease.LatestApi, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri?.AbsoluteUri != UpdateRelease.LatestApi)
                    throw new InvalidDataException("Unexpected metadata endpoint.");
                if (response.Content.Headers.ContentLength > MaximumMetadataBytes)
                    throw new InvalidDataException("Release metadata is too large.");
                await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var target = new MemoryStream();
                await CopyBoundedAsync(source, target, MaximumMetadataBytes, null, timeout.Token);
                metadata = target.ToArray();
            }
            var release = UpdateRelease.Parse(metadata, _currentVersion);
            if (release is null) { SetState(new("idle", null, null, "")); return; }
            attemptedVersion = release.Version;
            if (!_canInstall)
            {
                SetState(new("manual", release.Version, null, "Update available. Install it from the release page."));
                return;
            }
            EnsureSafePath(_cacheDirectory);
            Directory.CreateDirectory(_cacheDirectory);
            var installer = InstallerPath(release);
            if (!await IsVerifiedAsync(installer, release, linked.Token))
                await DownloadAsync(installer, release, linked.Token);
            _ready = release;
            RemoveObsoleteFiles(installer);
            SetState(new("ready", release.Version, 100, "Update verified and ready to install."));
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            _ready = null;
            SetState(new("idle", null, null, ""));
            throw;
        }
        catch (ObjectDisposedException) when (linked.IsCancellationRequested)
        {
            _ready = null;
            throw new OperationCanceledException(linked.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
            or System.Text.Json.JsonException or InvalidOperationException or FormatException or OperationCanceledException
            or CryptographicException or ArgumentException)
        {
            _ready = null;
            SetState(new("error", attemptedVersion, null, "Could not download or verify an update. The app will check again later."));
        }
        finally { _gate.Release(); }
    }

    public async Task<ReadyDesktopUpdate> GetReadyUpdateAsync(CancellationToken token = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _gate.WaitAsync(linked.Token);
        try
        {
            var release = _ready ?? throw new InvalidOperationException("No verified update is ready.");
            var path = InstallerPath(release);
            if (!_canInstall || !await IsVerifiedAsync(path, release, linked.Token))
            {
                _ready = null;
                SetState(new("error", release.Version, null, "The downloaded update could not be verified. Check for updates again."));
                throw new InvalidOperationException("The downloaded update could not be verified.");
            }
            return new ReadyDesktopUpdate(path, release.Version, release.Sha256, release.Size);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or CryptographicException)
        {
            var version = _ready?.Version;
            _ready = null;
            SetState(new("error", version, null, "The downloaded update could not be verified. Check for updates again."));
            throw new InvalidOperationException("The downloaded update could not be verified.", ex);
        }
        finally { _gate.Release(); }
    }

    private async Task DownloadAsync(string installer, UpdateRelease release, CancellationToken token)
    {
        var partial = installer + ".part";
        EnsureSafePath(partial);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        SetState(new("downloading", release.Version, 0, "Downloading update..."));
        try
        {
            using var response = await GetAssetAsync(release.DownloadUrl, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } length && length != release.Size)
                throw new InvalidDataException("Installer length mismatch.");
            await using (var source = await response.Content.ReadAsStreamAsync(timeout.Token))
            await using (var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
            {
                await CopyBoundedAsync(source, target, release.Size, copied =>
                    SetState(new("downloading", release.Version, (int)(copied * 100 / release.Size), "Downloading update...")), timeout.Token);
                await target.FlushAsync(timeout.Token);
            }
            if (!await IsVerifiedAsync(partial, release, timeout.Token)) throw new InvalidDataException("Installer verification failed.");
            EnsureSafePath(installer);
            File.Move(partial, installer, overwrite: true);
        }
        finally
        {
            // Only this exact app-owned partial file; never recurse or remove user data.
            try { EnsureSafePath(partial); File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<HttpResponseMessage> GetAssetAsync(Uri uri, CancellationToken token)
    {
        for (var redirects = 0; ; redirects++)
        {
            if (!UpdateRelease.IsAllowedDownloadRedirect(uri)) throw new InvalidDataException("Untrusted update host.");
            var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.RequestMessage?.RequestUri is not { } actual || actual != uri)
            { response.Dispose(); throw new InvalidDataException("Unexpected automatic redirect."); }
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (redirects >= 3 || location is null) throw new InvalidDataException("Update redirect limit.");
                uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                continue;
            }
            return response;
        }
    }

    private async Task<bool> IsVerifiedAsync(string path, UpdateRelease release, CancellationToken token)
    {
        EnsureSafePath(path);
        if (!File.Exists(path)) return false;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        if (stream.Length != release.Size) return false;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        return hash == release.Sha256 && _verifyFileVersion(path, release.Version);
    }

    private static bool VerifyExecutableVersion(string path, string expected)
    {
        var version = FileVersionInfo.GetVersionInfo(path).FileVersion;
        return Version.TryParse(version, out var parsed)
            && new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build)).ToString() == expected;
    }

    private string InstallerPath(UpdateRelease release) => Path.Combine(_cacheDirectory, $"ClaudeUsage-Setup-{release.Version}.exe");

    private void RemoveObsoleteFiles(string keep)
    {
        foreach (var path in Directory.EnumerateFiles(_cacheDirectory))
        {
            if (path == keep || !Regex.IsMatch(Path.GetFileName(path), @"^ClaudeUsage-Setup-\d+\.\d+\.\d+\.exe(\.part)?$", RegexOptions.CultureInvariant)) continue;
            try { EnsureSafePath(path); File.Delete(path); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private void EnsureSafePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full != _cacheDirectory && !full.StartsWith(_cacheDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update cache path is invalid.");
        for (var cursor = full; cursor is not null; cursor = Path.GetDirectoryName(cursor))
        {
            if (Path.Exists(cursor) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked update cache is not supported.");
        }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream target, long limit, Action<long>? progress, CancellationToken token)
    {
        var buffer = new byte[81920];
        long total = 0;
        int previousPercent = -1;
        while (true)
        {
            var read = await source.ReadAsync(buffer, token);
            if (read == 0) return;
            total += read;
            if (total > limit) throw new InvalidDataException("Update response exceeds its size limit.");
            await target.WriteAsync(buffer.AsMemory(0, read), token);
            var percent = (int)(total * 100 / limit);
            if (percent != previousPercent) { progress?.Invoke(total); previousPercent = percent; }
        }
    }

    private void SetState(DesktopUpdateState state)
    {
        _state = state;
        // Presentation subscribers must never break acquisition or its background task.
        foreach (var subscriber in StateChanged?.GetInvocationList() ?? [])
            try { ((Action<DesktopUpdateState>)subscriber)(state); } catch { }
    }

    public void Dispose()
    {
        lock (_startLock)
        {
            if (_disposed) return;
            _disposed = true;
            _stop.Cancel();
            // Do not dispose the semaphore/CTS while an in-flight cancellation unwinds.
            _http.Dispose();
        }
    }
}
