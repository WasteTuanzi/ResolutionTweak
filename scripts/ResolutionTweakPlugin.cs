using BepInEx;
using Menu;
using UnityEngine;
using RainWorldOptions = Options;

namespace Tuanzi.ResolutionTweak;

/// <summary>
/// ResolutionTweak 入口：保留雨世界逻辑分辨率与 Futile 单场景，模组只负责
/// (1) 用显示适配器选择真实窗口显示方式，(2) 用单趟呈现器把 Futile 合成帧送到窗口。
/// </summary>
[BepInPlugin("Tuanzi.ResolutionTweak", "ResolutionTweak", "2.2")]
public sealed partial class ResolutionTweakPlugin : BaseUnityPlugin
{
    public static ResolutionTweakPlugin Instance { get; private set; } = null!;
    private ResolutionOptions ModOptions { get; set; } = null!;
    private RainWorldOptions GameOptions { get; set; } = null!;

    private bool _initialized;

    private void Awake()
    {
        Instance = this;
        IL.Options.OnLoadFinished += RedirectDisplayWrites;
        IL.Menu.OptionsMenu.Update += RedirectDisplayWrites;
        PatchHelpingHand();
        On.Menu.OptionsMenu.ctor += OnOptionsMenuCtor;
        On.Menu.OptionsMenu.ValueOfSlider += OptionsMenuValueOfSlider;
        On.Menu.OptionsMenu.SliderSetValue += OptionsMenu_SliderSetValue;
        On.Menu.OptionsMenu.UpdateInfoText += OptionsMenuUpdateInfoText;
        On.Menu.OptionsMenu.Update += OnOptionsMenuUpdate;
        On.RainWorld.OnModsInit += OnRainWorldModsInit;
        On.Options.OnLoadFinished += OnOptionsLoadFinished;
    }

    private void UnbindOptions()
    {
        if (ModOptions is not null)
        {
            ModOptions.ScalingMode.OnChange -= UpdateFilter;
            ModOptions.Sharpness.OnChange -= UpdateSharpness;
            ModOptions.TargetWidth.OnChange -= OnTargetWidthChanged;
            ModOptions.ResizableWindow.OnChange -= ApplyResolution;
        }
    }

    private void OnDestroy()
    {
        if (_saveSharpnessAt != 0) SaveGameConfig();
        UnbindOptions();
        On.RainWorld.OnModsInit -= OnRainWorldModsInit;
        On.Options.OnLoadFinished -= OnOptionsLoadFinished;
        On.Menu.OptionsMenu.ctor -= OnOptionsMenuCtor;
        On.Menu.OptionsMenu.ValueOfSlider -= OptionsMenuValueOfSlider;
        On.Menu.OptionsMenu.SliderSetValue -= OptionsMenu_SliderSetValue;
        On.Menu.OptionsMenu.UpdateInfoText -= OptionsMenuUpdateInfoText;
        On.Menu.OptionsMenu.Update -= OnOptionsMenuUpdate;
        IL.Options.OnLoadFinished -= RedirectDisplayWrites;
        IL.Menu.OptionsMenu.Update -= RedirectDisplayWrites;
        _helpingHandHook?.Dispose();
        CleanupInputDisplay();
        _mouseMapping?.Dispose();
        _windowFrame.SetResizable(false);
        CleanupPresenter();
    }

    private void OnOptionsLoadFinished(On.Options.orig_OnLoadFinished orig, Options self)
    {
        orig(self);
        _displayReady = true;
        ApplyResolution();
    }

    private void OnRainWorldModsInit(On.RainWorld.orig_OnModsInit orig, RainWorld self)
    {
        orig(self);
        GameOptions = self.options;
        _displayReady = GameOptions.optionsLoaded;

        UnbindOptions();
        MachineConnector.SetRegisteredOI("Tuanzi.ResolutionTweak", ModOptions = new ResolutionOptions());
        ModOptions.ScalingMode.OnChange += UpdateFilter;
        ModOptions.Sharpness.OnChange += UpdateSharpness;
        ModOptions.TargetWidth.OnChange += OnTargetWidthChanged;
        ModOptions.ResizableWindow.OnChange += ApplyResolution;

        InitializePresenter();
        UpdateFilter();
        UpdateSharpness();
        PatchHelpingHand();
        PatchInputDisplayCompatibility();
        _initialized = true;
        if (_displayReady) ApplyResolution();
    }

    private int _screenW, _screenH;

    private void LateUpdate()
    {
        if (!_initialized) return;
        if (_saveSharpnessAt != 0 && Time.unscaledTime >= _saveSharpnessAt) SaveGameConfig();
        int width = Screen.width, height = Screen.height;
        if (width <= 0 || height <= 0) return;
        bool resized = width != _screenW || height != _screenH;
        if (_displayPending || _frameDelay != 0 || resized || _saveWidthAt != 0f)
            UpdateDisplay(width, height, resized);

        var source = Futile.screen?.renderTexture;
        if (!resized && ReferenceEquals(source, _lastSourceRT)) return;
        _screenW = width;
        _screenH = height;
        RefreshPresentation(source, width, height);
    }

    private void OnOptionsMenuCtor(On.Menu.OptionsMenu.orig_ctor orig, OptionsMenu self, ProcessManager manager)
    {
        orig(self, manager);
        _gameMenuTargetWidthUpdown = null;
        _gameMenuTargetWidthLabel = null;
        _lastWidthAutoState = null;
        _gameMenuResizable = null;
        _activeResolution = null;
        if (self.fullScreenButton == null) return;
        RefreshResolutionText(self);
        float x0 = SpaceSaveFilesEvenly(self);
        BuildGameMenuControls(self, x0);
    }
}
