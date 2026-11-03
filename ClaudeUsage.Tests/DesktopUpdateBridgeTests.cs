using Xunit;
using ClaudeUsage.Services;

namespace ClaudeUsage.Tests;

public sealed class DesktopUpdateBridgeTests
{
    [Theory]
    [InlineData("http://localhost:5005/?v=0.8.0", "http://localhost:5005/", true)]
    [InlineData("http://localhost:5005/index.html", "http://localhost:5005/index.html?v=0.8.0", true)]
    [InlineData("http://192.168.1.2:5005/", "http://localhost:5005/", false)]
    [InlineData("http://localhost:5006/", "http://localhost:5005/", false)]
    [InlineData("http://localhost:5005/", "https://example.com/", false)]
    [InlineData("http://localhost:5005/other.html", "http://localhost:5005/", false)]
    [InlineData("https://localhost:5005/", "http://localhost:5005/", false)]
    [InlineData("http://user@localhost:5005/", "http://localhost:5005/", false)]
    [InlineData("http://localhost.example.com:5005/", "http://localhost:5005/", false)]
    [InlineData(null, "http://localhost:5005/", false)]
    public void InstallationBridgeRequiresTheExactDesktopAppPage(string? source, string? top, bool expected) =>
        Assert.Equal(expected, DesktopUpdateBridgePolicy.IsTrustedPage(source, top, 5005));

    [Fact]
    public void InstallerScriptIsEmbeddedAndNoInstallHttpEndpointExists()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var project = File.ReadAllText(Path.Combine(root, "ClaudeUsage.csproj"));
        Assert.Contains("LogicalName=\"ClaudeUsage.tools.apply-desktop-update.ps1\"", project);
        var installer = File.ReadAllText(Path.Combine(root, "installer", "ClaudeUsage.nsi"));
        Assert.Contains("File \"${DIST_DIR}\\wwwroot\\desktop-updates.js\"", installer);
        Assert.Contains("Delete \"$INSTDIR\\wwwroot\\desktop-updates.js\"", installer);
        var app = File.ReadAllText(Path.Combine(root, "App.xaml.cs"));
        Assert.DoesNotContain("MapPost(\"/api/update", app);
        Assert.DoesNotContain("MapGet(\"/api/update", app);
        Assert.Contains("\"desktop-updates.js\"", app);
        var window = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        Assert.True(window.IndexOf("await UpdateInstaller.StartAsync", StringComparison.Ordinal) <
            window.IndexOf("((App)Application.Current).Quit();", StringComparison.Ordinal));
        Assert.Contains("ex is InvalidOperationException or System.Runtime.InteropServices.COMException", window);
    }
}
