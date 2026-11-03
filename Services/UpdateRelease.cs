using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeUsage.Services;

public sealed record DesktopUpdateState(string Status, string? Version, int? Percent, string Message,
    string ReleaseUrl = UpdateRelease.ReleasesPage);

public sealed record ReadyDesktopUpdate(string InstallerPath, string Version, string Sha256, long Size = 0);

// GitHub's authenticated HTTPS metadata is the trust source; the digest is not a publisher signature.
public sealed record UpdateRelease(string Version, Uri DownloadUrl, string Sha256, long Size)
{
    public const string ReleasesPage = "https://github.com/DabbleLabs-UK/claude-usage-desktop/releases/latest";
    public const string LatestApi = "https://api.github.com/repos/DabbleLabs-UK/claude-usage-desktop/releases/latest";
    public const long MaximumInstallerBytes = 256L * 1024 * 1024;
    private static readonly Regex StableTag = new(@"^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$", RegexOptions.CultureInvariant);
    private static readonly Regex Digest = new(@"^sha256:([a-fA-F0-9]{64})$", RegexOptions.CultureInvariant);

    public static UpdateRelease? Parse(ReadOnlyMemory<byte> json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (Read(root, "draft").GetBoolean() || Read(root, "prerelease").GetBoolean()) return null;
        var tag = Read(root, "tag_name").GetString() ?? "";
        if (!StableTag.IsMatch(tag) || !System.Version.TryParse(tag[1..], out var parsed))
            throw new InvalidDataException("Invalid stable release version.");
        if (parsed <= new Version(current.Major, current.Minor, Math.Max(0, current.Build))) return null;
        var name = $"ClaudeUsage-Setup-{tag[1..]}.exe";
        var matches = Read(root, "assets").EnumerateArray()
            .Where(asset => Read(asset, "name").GetString() == name).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Expected one release installer.");
        var asset = matches[0];
        if (Read(asset, "state").GetString() != "uploaded") throw new InvalidDataException("Installer is not uploaded.");
        var size = Read(asset, "size").GetInt64();
        if (size <= 0 || size > MaximumInstallerBytes) throw new InvalidDataException("Invalid installer size.");
        var digest = Digest.Match(Read(asset, "digest").GetString() ?? "");
        if (!digest.Success) throw new InvalidDataException("Installer digest is missing.");
        var url = Read(asset, "browser_download_url").GetString();
        var expected = $"https://github.com/DabbleLabs-UK/claude-usage-desktop/releases/download/{tag}/{name}";
        if (!string.Equals(url, expected, StringComparison.Ordinal)) throw new InvalidDataException("Unexpected installer URL.");
        return new UpdateRelease(tag[1..], new Uri(expected), digest.Groups[1].Value.ToUpperInvariant(), size);
    }

    private static JsonElement Read(JsonElement element, string property)
    {
        // Reject ambiguous metadata rather than trusting one of two duplicate fields.
        var matches = element.EnumerateObject().Where(p => p.NameEquals(property)).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Missing or ambiguous release metadata.");
        return matches[0].Value;
    }

    public static bool IsAllowedDownloadRedirect(Uri uri) => uri.IsAbsoluteUri
        && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.Fragment.Length == 0
        && (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase));
}
