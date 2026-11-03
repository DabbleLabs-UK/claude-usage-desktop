namespace ClaudeUsage.Services;

// Update actions exist only in the native bridge, never as LAN-accessible HTTP routes.
public static class DesktopUpdateBridgePolicy
{
    public static bool IsTrustedPage(string? source, string? topLevelSource, int port) =>
        IsLocalAppPage(source, port) && IsLocalAppPage(topLevelSource, port);

    private static bool IsLocalAppPage(string? source, int port) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttp && uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
        uri.Port == port && uri.UserInfo.Length == 0 &&
        (uri.AbsolutePath == "/" || uri.AbsolutePath == "/index.html");
}
