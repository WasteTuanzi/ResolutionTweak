using System;
using System.Linq;
using MonoMod.Cil;
using RWCustom;
using UnityEngine;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    private readonly WindowFrame _windowFrame = new();
    private bool _displayPending;
    private bool _displayReady;
    private int _frameDelay;
    private float _saveWidthAt;
    private bool _syncingWindowWidth;

    private void OnTargetWidthChanged()
    {
        if (!_syncingWindowWidth) ApplyResolution();
    }

    // Rain World 1.11.8 writes SetResolution(..., false) followed by fullScreen.
    // Redirect the pair only inside the two game methods. Keep the game's own
    // Futile RT rebuild, cursor, process switch and options handling intact.
    private static void RedirectDisplayWrites(ILContext il)
    {
        var sizes = il.Instrs.Where(i => i.MatchCall<Screen>("SetResolution")).ToArray();
        var modes = il.Instrs.Where(i => i.MatchCall<Screen>("set_fullScreen")).ToArray();
        if (sizes.Length == 0 || modes.Length == 0 ||
            sizes.Any(i => ((Mono.Cecil.MethodReference)i.Operand).FullName !=
                "System.Void UnityEngine.Screen::SetResolution(System.Int32,System.Int32,System.Boolean)"))
        {
            Instance.Logger.LogWarning($"[Display] Unrecognized display calls in {il.Method.Name}, leaving original method intact");
            return;
        }

        var size = il.Import(new Action<int, int, bool>(DeferSize).Method);
        var mode = il.Import(new Action<bool>(RequestDisplay).Method);
        foreach (var call in sizes) call.Operand = size;
        foreach (var call in modes) call.Operand = mode;
    }

    private static void DeferSize(int width, int height, bool fullscreen)
    {
        // The following mode write completes this request. The requested width
        // is the game's logical width, never a physical window size.
    }

    private static void RequestDisplay(bool temporaryMode) => Instance.ApplyResolution();

    public bool ResizableWindowEnabled => ModOptions?.ResizableWindow.Value ?? false;

    public bool TargetWidthIsAuto => GameOptions != null && GameOptions.fullScreen;

    // The 16:9 and 16:10 presets round their logical widths to whole texels.
    private double WindowAspect => GameOptions.ScreenSize.x switch
    {
        1366f => 16d / 9d,
        1229f => 16d / 10d,
        _ => (double)GameOptions.ScreenSize.x / GameOptions.ScreenSize.y
    };

    public IntVector2 TargetResolution
    {
        get
        {
            var desktop = Screen.currentResolution;
            var logical = GameOptions.ScreenSize;
            int maxW = desktop.width > 0 ? desktop.width : (int)logical.x;
            int maxH = desktop.height > 0 ? desktop.height : (int)logical.y;
            if (GameOptions.fullScreen) return new IntVector2(maxW, maxH);
            _windowFrame.LimitClientSize(ref maxW, ref maxH, ResizableWindowEnabled);
            double aspect = WindowAspect;
            int width = Mathf.Min(ModOptions.TargetWidth.Value, Mathf.Min(maxW, (int)Math.Round(maxH * aspect)));
            return new IntVector2(width, Mathf.Min(maxH, (int)Math.Round(width / aspect)));
        }
    }

    // Coalesce options, config and menu callbacks within the frame. Unity
    // recreates the window asynchronously, so attach its border after it settles.
    public void ApplyResolution() => _displayPending = true;

    private void UpdateDisplay(int width, int height, bool resized)
    {
        if (!_displayReady) return;
        if (_displayPending)
        {
            _displayPending = false;
            _saveWidthAt = 0f;
            if (!ResizableWindowEnabled || GameOptions.fullScreen) _windowFrame.SetResizable(false);
            var size = TargetResolution;
            var mode = GameOptions.fullScreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
            if (width != size.x || height != size.y || Screen.fullScreenMode != mode)
            {
                Screen.SetResolution(size.x, size.y, mode);
            }
            _frameDelay = 3;
            return;
        }

        if (_frameDelay != 0)
        {
            if (--_frameDelay == 0 && !GameOptions.fullScreen && !Screen.fullScreen)
                _windowFrame.SetResizable(ResizableWindowEnabled, WindowAspect);
            return;
        }

        if (!ResizableWindowEnabled || GameOptions.fullScreen || Screen.fullScreen) return;
        if (resized && width != _screenW) _saveWidthAt = Time.unscaledTime + 0.4f;
        if (_saveWidthAt == 0f || Time.unscaledTime < _saveWidthAt) return;
        _saveWidthAt = 0f;
        width = Mathf.Clamp(width, TargetWidthMin, TargetWidthMax);
        if (ModOptions.TargetWidth.Value == width) return;
        // Do not feed a native drag back into Screen.SetResolution. Both UI
        // surfaces should reflect the new width without reapplying it.
        _syncingWindowWidth = true;
        try
        {
            ModOptions.TargetWidth.Value = width;
            ModOptions.TargetWidth.BoundUIconfig?.ShowConfig();
            SaveGameConfig();
        }
        finally { _syncingWindowWidth = false; }
    }
}
