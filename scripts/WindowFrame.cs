using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace Tuanzi.ResolutionTweak;

/// <summary>Opt into native border dragging on the Unity player window only.</summary>
internal sealed class WindowFrame
{
    private const int Style = -16;
    private const int ThickFrame = 0x00040000;
    private const uint NoMove = 0x2, NoZOrder = 0x4, NoActivate = 0x10, FrameChanged = 0x20;
    private const uint Sizing = 0x0214, NcDestroy = 0x0082;
    private readonly SubclassProc _procedure;
    private IntPtr _window;
    private IntPtr _playerWindow;
    private bool _addedFrame;
    private double _aspect;

    public WindowFrame() => _procedure = HandleMessage;

    // WM_SIZING supplies an outer rectangle, in screen pixels. Work in client
    // pixels and keep the opposite corner fixed. Never resize from Unity Update.
    private IntPtr HandleMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
        UIntPtr id, UIntPtr data)
    {
        if (message == NcDestroy)
        {
            RemoveWindowSubclass(window, _procedure, id);
            _window = IntPtr.Zero;
            _addedFrame = false;
        }
        if (message != Sizing || lParam == IntPtr.Zero ||
            !GetClientRect(window, out var client) || !GetWindowRect(window, out var outer))
            return DefSubclassProc(window, message, wParam, lParam);

        int edge = wParam.ToInt32();
        var rect = Marshal.PtrToStructure<Bounds>(lParam);
        int borderW = outer.Right - outer.Left - client.Right;
        int borderH = outer.Bottom - outer.Top - client.Bottom;
        int width = rect.Right - rect.Left - borderW;
        int height = rect.Bottom - rect.Top - borderH;

        // WMSZ_LEFT/RIGHT = 1/2, TOP/BOTTOM = 3/6, corners = 4/5/7/8.
        if (edge == 3 || edge == 6)
            width = (int)Math.Round(height * _aspect);
        else if (edge != 1 && edge != 2)
        {
            // Project a diagonal drag onto the aspect line so either axis
            // can drive the resize without switching abruptly between axes.
            width = (int)Math.Round((width + height / _aspect) / (1 + 1 / (_aspect * _aspect)));
        }
        width = Math.Max(1, width);
        height = (int)Math.Round(width / _aspect);
        if (edge is 1 or 4 or 7) rect.Left = rect.Right - width - borderW;
        else rect.Right = rect.Left + width + borderW;
        if (edge is 3 or 4 or 5) rect.Top = rect.Bottom - height - borderH;
        else rect.Bottom = rect.Top + height + borderH;
        Marshal.StructureToPtr(rect, lParam, false);
        return new IntPtr(1);
    }

    public void SetResizable(bool enable, double aspect = 1)
    {
        if (Application.platform != RuntimePlatform.WindowsPlayer) return;
        if (!enable)
        {
            if (_window == IntPtr.Zero) return;
            RemoveWindowSubclass(_window, _procedure, new UIntPtr(1));
            if (_addedFrame) ChangeFrame(_window, false);
            _window = IntPtr.Zero;
            _addedFrame = false;
            return;
        }
        _aspect = aspect;

        IntPtr window = FindPlayerWindow();
        if (window == IntPtr.Zero) return;
        if (_window != window)
        {
            SetResizable(false);
            if (!SetWindowSubclass(window, _procedure, new UIntPtr(1), UIntPtr.Zero))
            {
                Debug.LogWarning("[ResolutionTweak] Could not enable proportional resizing");
                return;
            }
            _window = window;
        }
        if ((GetWindowLong(window, Style) & ThickFrame) == 0)
        {
            ChangeFrame(window, true);
            _addedFrame = true;
        }
    }

    private IntPtr FindPlayerWindow()
    {
        if (_playerWindow != IntPtr.Zero && IsWindow(_playerWindow)) return _playerWindow;
        IntPtr window = IntPtr.Zero;
        var name = new StringBuilder(64);
        EnumThreadWindows(GetCurrentThreadId(), (handle, _) =>
        {
            if (GetClassName(handle, name, name.Capacity) == 0 || name.ToString() != "UnityWndClass")
                return true;
            window = handle;
            return false;
        }, IntPtr.Zero);
        return _playerWindow = window;
    }

    // The desktop mode includes the taskbar and window decorations. Reserve
    // both when calculating the largest usable window on the current monitor.
    public void LimitClientSize(ref int width, ref int height, bool resizable)
    {
        if (Application.platform != RuntimePlatform.WindowsPlayer) return;
        var window = FindPlayerWindow();
        if (window == IntPtr.Zero) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref info)) return;

        int frameW, frameH;
        if (!Screen.fullScreen && GetClientRect(window, out var client) &&
            GetWindowRect(window, out var outer) && client.Right > 0 && client.Bottom > 0)
        {
            frameW = outer.Right - outer.Left - client.Right;
            frameH = outer.Bottom - outer.Top - client.Bottom;
        }
        else
        {
            var frame = new Bounds();
            const int caption = 0x00C00000;
            if (!AdjustWindowRect(ref frame, caption | (resizable ? ThickFrame : 0), false)) return;
            frameW = frame.Right - frame.Left;
            frameH = frame.Bottom - frame.Top;
        }
        int usableW = info.Work.Right - info.Work.Left - frameW;
        int usableH = info.Work.Bottom - info.Work.Top - frameH;
        if (usableW > 0 && usableH > 0)
        {
            width = Math.Min(width, usableW);
            height = Math.Min(height, usableH);
        }
    }

    // ReSharper disable Unity.PerformanceAnalysis
    private static void ChangeFrame(IntPtr window, bool enable)
    {
        int style = GetWindowLong(window, Style);
        int desired = enable ? style | ThickFrame : style & ~ThickFrame;
        if (style == desired) return;
        if (!GetClientRect(window, out var client) || !GetWindowRect(window, out var outer)) return;

        // Adding a resize border changes the non-client area. Preserve the client
        // pixels so enabling the checkbox alone never changes the render size.
        if (SetWindowLong(window, Style, desired) == 0)
        {
            Debug.LogWarning("[ResolutionTweak] Could not change window border");
            return;
        }
        const uint flags = NoMove | NoZOrder | NoActivate;
        int w = outer.Right - outer.Left, h = outer.Bottom - outer.Top;
        SetWindowPos(window, IntPtr.Zero, 0, 0, w, h, flags | FrameChanged);
        if (GetClientRect(window, out var after) && (client.Right != after.Right || client.Bottom != after.Bottom))
            SetWindowPos(window, IntPtr.Zero, 0, 0, w + client.Right - after.Right,
                h + client.Bottom - after.Bottom, flags);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Bounds Monitor, Work; public int Flags; }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool AdjustWindowRect(ref Bounds frame, int style, bool menu);
    private delegate IntPtr SubclassProc(IntPtr h, uint msg, IntPtr wp, IntPtr lp, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr h, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr h, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
    private delegate bool WindowCallback(IntPtr handle, IntPtr state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowCallback callback, IntPtr state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Bounds rect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Bounds rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
}
