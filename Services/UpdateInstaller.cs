using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClaudeUsage.Services;

// Only the registered desktop installation can replace itself. There is no HTTP install endpoint.
public static class UpdateInstaller
{
    private const string InstallKey = @"Software\DabbleLabs-UK\ClaudeUsage";
    private static readonly SemaphoreSlim HandoffGate = new(1, 1);
    public static string CacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeUsage", "updates");

    public static bool CanUpdateCurrentInstall()
    {
        try { GetTargetExecutable(); return true; }
        catch { return false; }
    }

    public static async Task StartAsync(string installerPath, string version, string sha256,
        CancellationToken cancellationToken = default)
    {
        if (!await HandoffGate.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("An update is already starting.");
        try
        {
            var target = GetTargetExecutable();
            if (!IsVersion(version) || !Regex.IsMatch(sha256, "\\A[0-9a-fA-F]{64}\\z"))
                throw new InvalidOperationException("The downloaded update could not be verified.");
            var installedVersion = GetVersion(target);
            if (Version.Parse(version) <= installedVersion)
                throw new InvalidOperationException("This update is not newer than the installed application.");
            AssertSafePath(CacheDirectory);
            var expectedPath = Path.Combine(CacheDirectory, $"ClaudeUsage-Setup-{version}.exe");
            if (!string.Equals(Path.GetFullPath(installerPath), expectedPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The update is not in the application update cache.");
            AssertSafePath(expectedPath);
            using (var file = new FileStream(expectedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken))
                        .Equals(sha256, StringComparison.OrdinalIgnoreCase) || GetVersion(expectedPath) != Version.Parse(version))
                    throw new InvalidOperationException("The downloaded update could not be verified.");
            }

            var helperPath = Path.Combine(CacheDirectory, "apply-update.ps1");
            AssertSafePath(helperPath);
            using var resource = typeof(UpdateInstaller).Assembly.GetManifestResourceStream(
                "ClaudeUsage.tools.apply-desktop-update.ps1")
                ?? throw new InvalidOperationException("The update helper is unavailable.");
            // Keep the helper read-locked until acknowledgement, so it cannot be replaced between
            // writing our embedded bytes and Windows PowerShell reading them.
            using (var output = new FileStream(helperPath, FileMode.Create, FileAccess.Write, FileShare.None))
                await resource.CopyToAsync(output, cancellationToken);
            using var helperLock = new FileStream(helperPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var handoff = Guid.NewGuid().ToString("N");
            var ready = Path.Combine(CacheDirectory, handoff + ".ready");
            var error = Path.Combine(CacheDirectory, handoff + ".error");
            using var parent = Process.GetCurrentProcess();
            var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            var start = new ProcessStartInfo(powershell)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = CacheDirectory,
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", helperPath,
                "-InstallerPath", expectedPath, "-TargetExe", target, "-ExpectedVersion", version,
                "-ExpectedSha256", sha256, "-ParentProcessId", Environment.ProcessId.ToString(),
                "-ParentStartTicks", parent.StartTime.ToUniversalTime().Ticks.ToString(), "-HandoffId", handoff })
                start.ArgumentList.Add(argument);
            using var helper = Process.Start(start)
                ?? throw new InvalidOperationException("The update helper could not start.");
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(20);
                while (DateTime.UtcNow < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AssertSafePath(ready);
                    AssertSafePath(error);
                    if (File.Exists(error) || helper.HasExited)
                        throw new InvalidOperationException("The update could not start safely. Please try again later.");
                    if (File.Exists(ready))
                    {
                        // Positive commitment prevents a delayed/timed-out helper from updating
                        // later when the user exits normally. Publish this marker atomically.
                        var commit = Path.Combine(CacheDirectory, handoff + ".commit");
                        var pending = commit + ".tmp";
                        AssertSafePath(commit);
                        AssertSafePath(pending);
                        File.WriteAllText(pending, "commit");
                        cancellationToken.ThrowIfCancellationRequested();
                        File.Move(pending, commit);
                        return;
                    }
                    await Task.Delay(100, cancellationToken);
                }
                throw new InvalidOperationException("The update helper did not become ready. The application has not been closed.");
            }
            finally
            {
                foreach (var path in new[] { ready, error })
                {
                    try { AssertSafePath(path); if (File.Exists(path)) File.Delete(path); }
                    catch { /* helper also removes its own acknowledgement files on exit */ }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("The update could not start safely. The application has not been closed.");
        }
        finally { HandoffGate.Release(); }
    }

    private static string GetTargetExecutable()
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Automatic installation requires Windows.");
        var target = Environment.ProcessPath ?? throw new InvalidOperationException("This launch cannot update itself.");
        using var key = Registry.CurrentUser.OpenSubKey(InstallKey);
        var directory = key?.GetValue("InstallDir") as string;
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            throw new InvalidOperationException("Automatic installation is available for installed desktop copies only.");
        var full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar);
        if (full.Length <= (Path.GetPathRoot(full)?.Length ?? 0) || full.Equals(user, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(target, Path.Combine(full, "ClaudeUsage.exe"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This launch does not match the registered desktop installation.");
        AssertSafePath(target);
        if (!File.Exists(target)) throw new InvalidOperationException("The installed executable is unavailable.");
        return target;
    }

    private static bool IsVersion(string version) => Regex.IsMatch(version,
        "\\A(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\z") && Version.TryParse(version, out _);

    private static Version GetVersion(string path)
    {
        var version = FileVersionInfo.GetVersionInfo(path).FileVersion;
        if (!Version.TryParse(version, out var parsed))
            throw new InvalidOperationException("The application version could not be verified.");
        return new Version(parsed.Major, parsed.Minor, parsed.Build);
    }

    private static void AssertSafePath(string path)
    {
        var cursor = Path.GetFullPath(path);
        while (cursor is not null)
        {
            if ((File.Exists(cursor) || Directory.Exists(cursor))
                && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Automatic updates cannot use linked directories or files.");
            cursor = Path.GetDirectoryName(cursor);
        }
    }
}
