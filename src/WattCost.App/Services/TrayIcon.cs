using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WattCost.App.Services;

/// <param name="Text">Null draws a line between groups.</param>
internal sealed record TrayItem(string? Text, Action? Run = null, bool Checked = false);

/// <summary>
/// The icon beside the clock, with its menu. WinUI has none of its own, so this uses Windows directly.
/// Its hidden window also hears when Windows or the installer asks the app to close. Create it on the UI thread.
/// </summary>
internal sealed unsafe partial class TrayIcon : IDisposable
{
    private const uint Close = 0x10, EndSession = 0x16, ContextMenu = 0x7B, Null = 0, IconMessage = 0x8001;
    private const uint Select = 0x400, KeySelect = 0x401;
    private const uint Add = 0, Modify = 1, Delete = 2, SetVersion = 4;
    private const int MaxTip = 127;

    private static TrayIcon? s_current;
    private readonly Func<IReadOnlyList<TrayItem>> _menu;
    private readonly Action _open, _quit;
    private readonly bool _rightToLeft;
    private readonly uint _taskbarCreated;
    private readonly nint _window, _icon;
    private string _tip = "WattCost";

    public TrayIcon(string iconPath, bool rightToLeft, Action open, Action quit, Func<IReadOnlyList<TrayItem>> menu)
    {
        (_open, _quit, _menu, _rightToLeft) = (open, quit, menu, rightToLeft);
        s_current = this;
        var module = GetModuleHandleW(0);
        fixed (char* name = "WattCost.Tray")
        {
            var type = new WindowClass { Size = (uint)sizeof(WindowClass), Procedure = &OnMessage, Module = module, Name = name };
            RegisterClassExW(in type);
            // A real, never shown window: message-only ones are not told when the taskbar restarts.
            _window = CreateWindowExW(0, name, name, 0, 0, 0, 0, 0, 0, 0, module, 0);
        }
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        const int smallIconWidth = 49, smallIconHeight = 50;
        const uint image = 1, fromFile = 0x10;
        var dpi = GetDpiForSystem();
        _icon = LoadImageW(0, iconPath, image, GetSystemMetricsForDpi(smallIconWidth, dpi), GetSystemMetricsForDpi(smallIconHeight, dpi), fromFile);
        Show();
    }

    /// <summary>Shown while the pointer rests on the icon.</summary>
    public void SetTip(string text)
    {
        if (text.Length > MaxTip) text = text[..MaxTip];
        if (text == _tip) return;
        _tip = text;
        Send(Modify);
    }

    private void Show()
    {
        Send(Add);
        Send(SetVersion);
    }

    private void Send(uint command)
    {
        const uint message = 1, icon = 2, tip = 4, showTip = 0x80, version = 4;
        var data = new IconData { Size = (uint)sizeof(IconData), Window = _window, Id = 1, Flags = message | icon | tip | showTip, Message = IconMessage, Icon = _icon, Version = version };
        _tip.AsSpan().CopyTo(new Span<char>(data.Tip, MaxTip));
        Shell_NotifyIconW(command, in data);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnMessage(nint window, uint message, nint w, nint l)
    {
        // An exception must not travel into Windows code.
        try { if (s_current is { } tray && tray.Handle(message, w, l)) return 0; }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Error(e); }
        return DefWindowProcW(window, message, w, l);
    }

    private bool Handle(uint message, nint w, nint l)
    {
        if (message == _taskbarCreated) { Show(); return true; }
        switch (message)
        {
            case IconMessage:
                switch ((uint)l & 0xFFFF)
                {
                    case Select or KeySelect: _open(); break;
                    case ContextMenu: ShowMenu((short)w, (short)(w >> 16)); break;
                }
                return true;
            case Close: _quit(); return true;
            case EndSession when w != 0: _quit(); return true;
            default: return false;
        }
    }

    private void ShowMenu(int x, int y)
    {
        const uint text = 0, isChecked = 8, separator = 0x800;
        const uint returnChoice = 0x100, rightButton = 2, layoutRightToLeft = 0x8000;
        var items = _menu();
        var menu = CreatePopupMenu();
        for (var i = 0; i < items.Count; i++)
            AppendMenuW(menu, items[i].Text is null ? separator : text | (items[i].Checked ? isChecked : 0), (nuint)(i + 1), items[i].Text);
        // Without these two, the menu would stay open after clicking elsewhere.
        SetForegroundWindow(_window);
        var choice = TrackPopupMenuEx(menu, returnChoice | rightButton | (_rightToLeft ? layoutRightToLeft : 0), x, y, _window, 0);
        PostMessageW(_window, Null, 0, 0);
        DestroyMenu(menu);
        if (choice > 0) items[choice - 1].Run?.Invoke();
    }

    public void Dispose()
    {
        if (s_current != this) return;
        s_current = null;
        Send(Delete);
        DestroyWindow(_window);
        DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size, Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint> Procedure;
        public int ClassExtra, WindowExtra;
        public nint Module, Icon, Cursor, Background;
        public char* MenuName;
        public char* Name;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint command, in IconData data);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetModuleHandleW(nint name);

    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(in WindowClass type);

    [LibraryImport("user32.dll")]
    private static partial nint CreateWindowExW(uint extended, char* type, char* title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint w, nint l);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadImageW(nint module, string name, uint type, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint menu, uint flags, nuint id, string? text);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint area);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint w, nint l);
}
