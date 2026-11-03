using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ClaudeUsage.Services;

// Pair the native workspace-coordinate APIs so taskbar placement and mixed-DPI moves do not
// accumulate coordinate conversions. Windows also rescues positions on disconnected monitors.
public sealed class WindowPlacement : IDisposable
{
    private readonly Window _window;
    private readonly WindowPlacementStore _store;
    private readonly WindowPlacementData? _saved;
    private readonly DispatcherTimer _saveTimer;
    private bool _ready;
    private bool _disposed;
    private bool _lastNonMinimizedMaximized;

    public WindowPlacement(Window window)
    {
        _window = window;
        _store = new WindowPlacementStore();
        _saved = _store.Load();
        _lastNonMinimizedMaximized = _saved?.Maximized ?? false;
        if (_saved is not null) _window.WindowStartupLocation = WindowStartupLocation.Manual;
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _saveTimer.Tick += OnSaveTick;
        _window.SourceInitialized += OnSourceInitialized;
        _window.Loaded += OnLoaded;
        _window.LocationChanged += OnPlacementChanged;
        _window.SizeChanged += OnSizeChanged;
        _window.StateChanged += OnPlacementChanged;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (_saved is null) return;
        var placement = new NativePlacement
        {
            Length = (uint)Marshal.SizeOf<NativePlacement>(),
            ShowCommand = _saved.Maximized ? 3u : 1u,
            MinPosition = new NativePoint { X = -1, Y = -1 },
            MaxPosition = new NativePoint { X = -1, Y = -1 },
            NormalPosition = new NativeRect
            {
                Left = _saved.Left, Top = _saved.Top, Right = _saved.Right, Bottom = _saved.Bottom,
            },
        };
        if (!SetWindowPlacement(new WindowInteropHelper(_window).Handle, ref placement))
            _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Initial native placement/layout callbacks must not replace the saved rectangle.
        _ready = true;
    }

    private void OnPlacementChanged(object? sender, EventArgs e)
    {
        if (_window.WindowState != WindowState.Minimized)
            _lastNonMinimizedMaximized = _window.WindowState == WindowState.Maximized;
        QueueSave();
    }
    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => QueueSave();

    private void QueueSave()
    {
        if (!_ready || _disposed) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnSaveTick(object? sender, EventArgs e) => Save();

    public void Save()
    {
        _saveTimer.Stop();
        if (!_ready || _disposed) return;
        var handle = new WindowInteropHelper(_window).Handle;
        if (handle == IntPtr.Zero) return;
        var native = new NativePlacement { Length = (uint)Marshal.SizeOf<NativePlacement>() };
        if (!GetWindowPlacement(handle, ref native)) return;
        var rect = native.NormalPosition;
        var data = WindowPlacementData.FromNative(rect.Left, rect.Top, rect.Right, rect.Bottom,
            native.ShowCommand, native.Flags, _lastNonMinimizedMaximized);
        if (data is not null) _store.Save(data);
    }

    public bool Reset()
    {
        _saveTimer.Stop();
        return _store.Reset();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _saveTimer.Stop();
        _saveTimer.Tick -= OnSaveTick;
        _window.SourceInitialized -= OnSourceInitialized;
        _window.Loaded -= OnLoaded;
        _window.LocationChanged -= OnPlacementChanged;
        _window.SizeChanged -= OnSizeChanged;
        _window.StateChanged -= OnPlacementChanged;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePlacement
    {
        public uint Length;
        public uint Flags;
        public uint ShowCommand;
        public NativePoint MinPosition;
        public NativePoint MaxPosition;
        public NativeRect NormalPosition;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr window, ref NativePlacement placement);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(IntPtr window, ref NativePlacement placement);
}
