using System.Collections;
using BepInEx;
using Menu;
using MonoMod.RuntimeDetour;
using RWCustom;
using Tuanzi.Utils;
using UnityEngine;
using RainWorldOptions = Options;

namespace Tuanzi.ResolutionTweak;

[BepInPlugin("Tuanzi.ResolutionTweak", "ResolutionTweak", "1.1")]
public sealed class ResolutionTweakPlugin : BaseUnityPlugin
{
    public static ResolutionTweakPlugin Instance { get; private set; } = null!;
    private ResolutionOptions ModOptions { get; set; } = null!;
    private RainWorldOptions GameOptions { get; set; } = null!;

    private UvRectScaler _scaler = null!;
    private bool _initialized;


    public IntVector2 TargetResolution =>
        GameOptions.fullScreen ? GetBestFullScreenResolution() : GetWindowedScreenResolution();

    //分辨率切换Hook
    private static readonly Action<int, int, bool> ScreenSetResolutionTrampoline;
    private static readonly NativeDetour ScreenSetResolutionDetour;

    static ResolutionTweakPlugin()
    {
        ScreenSetResolutionDetour = new Action<int, int, bool>(HookScreenSetResolution)
            .HookToStatic(new Action<int, int, bool>(Screen.SetResolution).Method, out ScreenSetResolutionTrampoline);
    }

    //Unity事件
    private void Awake()
    {
        Instance = this;
        ModOptions = new ResolutionOptions();
        On.Menu.OptionsMenu.ctor += OnOptionsMenuCtor;
        On.RainWorld.OnModsInit += OnRainWorldModsInit;
    }

    private void OnDestroy()
    {
        ScreenSetResolutionDetour?.Dispose();
        On.Menu.OptionsMenu.ctor -= OnOptionsMenuCtor;
        On.RainWorld.OnModsInit -= OnRainWorldModsInit;
    }

    private IEnumerator FixFullScreenResolution()
    {
        Screen.fullScreen = false;
        for (var i = 0; i < 40; i++)
        {
            yield return new WaitForFixedUpdate();
        }
        Screen.fullScreen = false;
        for (var i = 0; i < 10; i++)
        {
            yield return new WaitForFixedUpdate();
        }
        if (!GameOptions.fullScreen) yield break;
        Logger.LogInfo("🔧 FixFullScreenResolution");
        Screen.fullScreen = true;
    }

    //初始化
    private void OnRainWorldModsInit(On.RainWorld.orig_OnModsInit orig, RainWorld self)
    {
        orig(self);
        GameOptions = self.options;
        MachineConnector.SetRegisteredOI("Tuanzi.ResolutionTweak", ModOptions);
        Logger.LogInfo("✅ ResolutionTweak initialized");
        _initialized = true;
        _scaler = Futile.instance.gameObject.AddComponent<UvRectScaler>().WithLogger(Logger).WithOption(ModOptions);
        ApplyResolution();
        StartCoroutine(FixFullScreenResolution());
    }
    


    private IntVector2 GetBestFullScreenResolution()
    {
        var resolutions = Screen.resolutions;
        if (resolutions.Length == 0) return new IntVector2(1920, 1080);
        var selectResolution = RainWorldOptions.screenResolutions[GameOptions.resolution];
        var aspectRatio = selectResolution.x / selectResolution.y;
        var best = new IntVector2((int)selectResolution.x, (int)selectResolution.y);
        foreach (var res in resolutions)
        {
            var aspect = (float)res.width / res.height;
            if (Mathf.Abs(aspect - aspectRatio) < 0.05)
                best = new IntVector2(res.width, res.height);
        }
        return best;
    }

    private IntVector2 GetWindowedScreenResolution()
    {
        var aspect = RainWorldOptions.screenResolutions[GameOptions.resolution];
        var maxResolution = Screen.currentResolution;
        //防止height超出显示器高度
        var width = Mathf.Min(ModOptions.TargetWidth.Value, maxResolution.height * aspect.x / aspect.y);
        var height = width * aspect.y / aspect.x;
        return new IntVector2(Mathf.RoundToInt(width), Mathf.RoundToInt(height));
    }

    private void ApplyResolution()
    {
        var target = TargetResolution;
        var src = RainWorldOptions.screenResolutions[GameOptions.resolution];
        _scaler.OnResolutionChanged(ref target, (int)src.x, (int)src.y);
        ScreenSetResolutionTrampoline(target.x, target.y, GameOptions.fullScreen);
    }

    public void ReapplySettings()
    {
        if (!_initialized) return;
        _scaler.WithOption(ModOptions);
        ApplyResolution();
    }

    //Hook雨世界本体更改分辨率
    private static void HookScreenSetResolution(int width, int height, bool fullscreen)
    {
        if (!Instance._initialized)
        {
            ScreenSetResolutionTrampoline(width, height, false);
            return;
        }

        var res = Instance.TargetResolution;
        Instance._scaler.OnResolutionChanged(ref res, width, height);
        ScreenSetResolutionTrampoline(res.x, res.y, fullscreen);
    }

    //修改选项界面显示
    private static void OnOptionsMenuCtor(On.Menu.OptionsMenu.orig_ctor orig, OptionsMenu self, ProcessManager manager)
    {
        orig(self, manager);
        foreach (var btn in self.screenResolutionButtons)
        {
            if (!btn.AmISelected) continue;
            btn.menuLabel.text = $"{Screen.width} x {Screen.height} [{RainWorldOptions.aspectRatioStrings[btn.buttonArrayIndex]}]";
        }
    }
}