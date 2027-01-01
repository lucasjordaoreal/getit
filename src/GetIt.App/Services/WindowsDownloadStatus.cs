using System.Runtime.InteropServices;
using GetIt_App.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace GetIt_App.Services;

internal sealed class WindowsDownloadStatus : IDisposable
{
    private readonly Window _window;
    private readonly MainPageViewModel _queue;
    private readonly WindowProc _procedure;
    private readonly nint _handle;
    private readonly ITaskbarList3? _bar;
    private const uint Callback = 0x8000 + 83;
    private bool _visible;
    private string? _openPath;
    private bool _hidden;
    private readonly bool _hooked;
    private readonly DispatcherTimer _timeout = new() { Interval = TimeSpan.FromSeconds(20) };

    public WindowsDownloadStatus(Window window, MainPageViewModel queue)
    {
        _window = window;
        _queue = queue;
        _handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _procedure = OnMessage;
        _hooked = SetWindowSubclass(_handle, _procedure, 83, 0);
        _timeout.Tick += (_, _) =>
        {
            _timeout.Stop();
            if (!_hidden) RemoveIcon();
        };
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11D0-958A-006097C9A090"));
            if (type != null && Activator.CreateInstance(type) is ITaskbarList3 bar && bar.HrInit() >= 0)
                _bar = bar;
        }
        catch (Exception ex) { AppLogger.LogWarning($"Taskbar integration unavailable: {ex.Message}"); }
        queue.PropertyChanged += Update;
        queue.Finished += Notify;
        window.AppWindow.Changed += CheckMinimized;
    }

    private void Update(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_bar == null || e.PropertyName is not (nameof(_queue.TotalProgress) or nameof(_queue.IsPaused)
            or nameof(_queue.IsDownloadingAll))) return;
        if (!_queue.IsDownloadingAll) _bar.SetProgressState(_handle, 0);
        else
        {
            _bar.SetProgressValue(_handle, (ulong)Math.Clamp(_queue.TotalProgress, 0, 100), 100);
            _bar.SetProgressState(_handle, _queue.IsPaused ? 8u : 2u);
        }
    }

    private void CheckMinimized(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_hooked || _hidden || !_queue.IsDownloadingAll || !_queue.Options.MinimizeToTray ||
            sender.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
        if (!ShowIcon()) return;
        _hidden = true;
        sender.Hide();
    }

    private nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message != Callback) return DefSubclassProc(hwnd, message, wParam, lParam);
        if ((int)lParam is 0x202 or 0x205 or 0x405)
        {
            var media = (int)lParam == 0x405 ? _openPath : null;
            _window.DispatcherQueue.TryEnqueue(() =>
            {
                _window.AppWindow.Show();
                if (_window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.Restore();
                _window.Activate();
                _hidden = false;
                if (media != null) MainPage.OpenMedia(media);
                RemoveIcon();
            });
        }
        return 0;
    }

    private IconData Data() => new()
    {
        Size = (uint)Marshal.SizeOf<IconData>(),
        Window = _handle,
        Id = 83,
        Message = Callback,
        Tip = "GetIt • Clique para abrir",
        Icon = LoadIcon(0, 32516),
        Info = "",
        Title = "GetIt"
    };

    private bool ShowIcon()
    {
        if (_visible) return true;
        var icon = Data();
        icon.Flags = 1 | 2 | 4;
        return _visible = Shell_NotifyIcon(0, ref icon);
    }

    private void Notify(string message)
    {
        if (!ShowIcon()) return;
        var icon = Data();
        icon.Flags = 16;
        _openPath = _queue.NotificationFile;
        icon.Info = message + (_openPath != null ? " Clique para abrir o último arquivo." : "");
        icon.InfoFlags = 1;
        Shell_NotifyIcon(1, ref icon);
        _timeout.Stop();
        _timeout.Start();
    }

    private void RemoveIcon()
    {
        if (!_visible) return;
        var icon = Data();
        Shell_NotifyIcon(2, ref icon);
        _visible = false;
    }

    public void Dispose()
    {
        _queue.PropertyChanged -= Update;
        _queue.Finished -= Notify;
        _window.AppWindow.Changed -= CheckMinimized;
        _timeout.Stop();
        RemoveIcon();
        if (_hooked) RemoveWindowSubclass(_handle, _procedure, 83);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }

    private delegate nint WindowProc(nint window, uint msg, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint window, WindowProc callback, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint window, WindowProc callback, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint msg, nuint wParam, nint lParam);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint action, ref IconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadIcon(nint module, nint name);

    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEA84"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(nint hwnd);
        [PreserveSig] int DeleteTab(nint hwnd);
        [PreserveSig] int ActivateTab(nint hwnd);
        [PreserveSig] int SetActiveAlt(nint hwnd);
        [PreserveSig] int MarkFullscreenWindow(nint hwnd, int full);
        [PreserveSig] int SetProgressValue(nint hwnd, ulong value, ulong total);
        [PreserveSig] int SetProgressState(nint hwnd, uint state);
    }
}
