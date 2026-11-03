using System.Text.Json;
using ClaudeUsage.Services;
using Xunit;

namespace ClaudeUsage.Tests;

public sealed class WindowPlacementTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ClaudeUsage-placement-tests-" + Guid.NewGuid().ToString("N"));
    private string PlacementPath => Path.Combine(_directory, "window-placement.json");
    private static readonly WindowPlacementData Normal = new(1, -900, 50, -480, 770, false);

    [Theory]
    [InlineData(2u, true)]
    [InlineData(6u, true)]
    [InlineData(7u, true)]
    [InlineData(11u, true)]
    [InlineData(1u, false)]
    public void MinimizedCapturePreservesPriorMaximizedStateWhenWindowsReturnsZeroFlags(uint show, bool expected)
    {
        var data = WindowPlacementData.FromNative(-900, 50, -480, 770, show, 0, true);
        Assert.NotNull(data);
        Assert.Equal(expected, data.Maximized);
    }

    public WindowPlacementTests() => Directory.CreateDirectory(_directory);

    [Theory]
    [InlineData(1u, 0u, false)]
    [InlineData(3u, 0u, true)]
    [InlineData(2u, 0u, false)]
    [InlineData(2u, 2u, true)]
    [InlineData(6u, 2u, true)]
    [InlineData(7u, 2u, true)]
    [InlineData(11u, 2u, true)]
    [InlineData(1u, 2u, false)]
    public void NativeStateRetainsNormalRectangleButNeverPersistsMinimized(uint show, uint flags, bool maximized)
    {
        var data = WindowPlacementData.FromNative(-900, 50, -480, 770, show, flags);
        Assert.NotNull(data);
        Assert.Equal(Normal with { Maximized = maximized }, data);
    }

    [Theory]
    [InlineData(0, 0, 0, 720)]
    [InlineData(0, 0, 420, 0)]
    [InlineData(420, 0, 0, 720)]
    [InlineData(int.MinValue, 0, int.MaxValue, 720)]
    [InlineData(0, int.MinValue, 420, int.MaxValue)]
    [InlineData(0, 0, 100001, 720)]
    [InlineData(0, 0, 420, 100001)]
    public void InvalidNativeBoundsAreRejectedWithoutIntegerOverflow(int left, int top, int right, int bottom) =>
        Assert.Null(WindowPlacementData.FromNative(left, top, right, bottom, 1, 0));

    [Fact]
    public void RoundTripKeepsNegativeMonitorCoordinatesSizeAndMaximizedState()
    {
        var store = new WindowPlacementStore(PlacementPath);
        Assert.Null(store.Load());
        Assert.True(store.Save(Normal));
        Assert.Equal(Normal, new WindowPlacementStore(PlacementPath).Load());
        var maximized = Normal with { Maximized = true };
        Assert.True(store.Save(maximized));
        Assert.Equal(maximized, store.Load());
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"schemaVersion\":2,\"left\":0,\"top\":0,\"right\":420,\"bottom\":720,\"maximized\":false}")]
    [InlineData("{\"schemaVersion\":1,\"left\":0,\"top\":0,\"right\":0,\"bottom\":720,\"maximized\":false}")]
    [InlineData("{\"schemaVersion\":1,\"left\":0,\"left\":10,\"top\":0,\"right\":420,\"bottom\":720,\"maximized\":false}")]
    [InlineData("{\"schemaVersion\":1,\"left\":0,\"top\":0,\"right\":1e100,\"bottom\":720,\"maximized\":false}")]
    public void InvalidSavedDataFallsBackWithoutChangingTheFile(string json)
    {
        File.WriteAllText(PlacementPath, json);
        Assert.Null(new WindowPlacementStore(PlacementPath).Load());
        Assert.Equal(json, File.ReadAllText(PlacementPath));
    }

    [Fact]
    public void OversizedSavedFileIsIgnoredWithoutRewriting()
    {
        var json = new string(' ', 5000);
        File.WriteAllText(PlacementPath, json);
        Assert.Null(new WindowPlacementStore(PlacementPath).Load());
        Assert.Equal(json, File.ReadAllText(PlacementPath));
    }

    [Fact]
    public void InvalidSaveCannotReplaceAValidRecord()
    {
        var store = new WindowPlacementStore(PlacementPath);
        Assert.True(store.Save(Normal));
        Assert.False(store.Save(Normal with { SchemaVersion = 2 }));
        Assert.False(store.Save(Normal with { Right = Normal.Left }));
        Assert.Equal(Normal, store.Load());
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void LockedDestinationPreservesLastGoodRecordAndRemovesOwnedTemporaryFile()
    {
        var store = new WindowPlacementStore(PlacementPath);
        Assert.True(store.Save(Normal));
        using (var locked = new FileStream(PlacementPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(store.Save(Normal with { Maximized = true }));
        Assert.Equal(Normal, store.Load());
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void ResetDoesNotAllowExitToRecreateTheFileButNextInstanceCanSave()
    {
        var store = new WindowPlacementStore(PlacementPath);
        Assert.True(store.Save(Normal));
        Assert.True(store.Reset());
        Assert.False(File.Exists(PlacementPath));
        Assert.False(store.Save(Normal));
        Assert.False(File.Exists(PlacementPath));
        var next = new WindowPlacementStore(PlacementPath);
        Assert.True(next.Save(Normal));
        Assert.Equal(Normal, next.Load());
    }

    [Fact]
    public void UnwritableParentIsHarmless()
    {
        var parent = Path.Combine(_directory, "not-a-directory");
        File.WriteAllText(parent, "preserve");
        var store = new WindowPlacementStore(Path.Combine(parent, "window-placement.json"));
        Assert.Null(store.Load());
        Assert.False(store.Save(Normal));
        Assert.Equal("preserve", File.ReadAllText(parent));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
