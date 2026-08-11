using BepInEx;
using Menu;
using RWCustom;
using UnityEngine;
using RainWorldOptions = Options;

namespace Tuanzi.ResolutionTweak;

[BepInPlugin("Tuanzi.ResolutionTweak", "ResolutionTweak", "1.3")]
public sealed partial class ResolutionTweakPlugin : BaseUnityPlugin
{
    public static ResolutionTweakPlugin Instance { get; private set; } = null!;
    private ResolutionOptions ModOptions { get; set; } = null!;
    private RainWorldOptions GameOptions { get; set; } = null!;
    
    private bool _initialized;
    const float AspectRatioTolerance = 0.05f;

    /// <summary>
    /// 当前应使用的目标分辨率:全屏时取最接近配置比例的显示器原生分辨率,窗口化时按目标宽度计算。
    /// </summary>
    public IntVector2 TargetResolution =>
        GameOptions.fullScreen ? GetBestFullScreenResolution() : GetWindowedScreenResolution();

    // Unity事件
    /// <summary>BepInEx 启动入口:注册所有 Hook 并保存单例。</summary>
    private void Awake()
    {
        Instance = this;
        On.Menu.OptionsMenu.ctor += OnOptionsMenuCtor;
        On.Menu.OptionsMenu.ValueOfSlider += OptionsMenuValueOfSlider;
        On.Menu.OptionsMenu.SliderSetValue += OptionsMenu_SliderSetValue;
        On.Menu.OptionsMenu.UpdateInfoText += OptionsMenuUpdateInfoText;
        On.RainWorld.OnModsInit += OnRainWorldModsInit;
    }

    /// <summary>卸载时取消所有 Hook 并释放着色器资源。</summary>
    private void OnDestroy()
    {
        ScreenSetResolutionDetour?.Dispose();
        On.RainWorld.OnModsInit -= OnRainWorldModsInit;
        On.Menu.OptionsMenu.ctor -= OnOptionsMenuCtor;
        On.Menu.OptionsMenu.ValueOfSlider -= OptionsMenuValueOfSlider;
        On.Menu.OptionsMenu.SliderSetValue -= OptionsMenu_SliderSetValue;
        On.Menu.OptionsMenu.UpdateInfoText -= OptionsMenuUpdateInfoText;
        CleanupScaler();
    }
    
    /// <summary>修复部分比例显示器默认全屏模式下画面拉伸问题:改为真全屏前先短暂退出全屏。</summary>
    /// <returns>协程等待句柄。</returns>
    private IEnumerator<WaitForFixedUpdate> FixFullScreenResolution()
    {
        var maxResolution = Screen.currentResolution;
        var selectedResolution = RainWorldOptions.screenResolutions[GameOptions.resolution];
        var aspectRatio = maxResolution.width / maxResolution.height;
        var selectedAspectRatio = selectedResolution.x / selectedResolution.y;
        if (Mathf.Abs(aspectRatio - selectedAspectRatio) < AspectRatioTolerance) yield break;
        //显示器比例不符合配置的比例，为全屏拉伸补丁
        Screen.fullScreen = false;
        //防抖，延迟设置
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

    /// <summary>初始化入口(OnModsInit Hook):绑定配置、初始化着色器并应用分辨率。</summary>
    /// <param name="orig">原生 OnModsInit 委托。</param>
    /// <param name="self">雨世界 RainWorld 实例。</param>
    private void OnRainWorldModsInit(On.RainWorld.orig_OnModsInit orig, RainWorld self)
    {
        orig(self);
        var field = typeof(RainWorld).GetField("dlcsInstalled");
        List<string> dlcs = ["downpour", "watcher"];
        field.SetValue(self,dlcs);
        GameOptions = self.options;
        MachineConnector.SetRegisteredOI("Tuanzi.ResolutionTweak",ModOptions = new ResolutionOptions() );
        InitializeScaler();
        ApplyResolution();
        StartCoroutine(FixFullScreenResolution());
        _initialized = true;
        Logger.LogInfo("✅ ResolutionTweak initialized");
    }

    /// <summary>全屏模式下,取与当前配置比例最接近的显示器原生分辨率(避免拉伸)。</summary>
    /// <returns>推荐的全屏分辨率;无可用分辨率时退回 1920x1080。</returns>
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
            if (Mathf.Abs(aspect - aspectRatio) < AspectRatioTolerance)
                best = new IntVector2(res.width, res.height);
        }
        return best;
    }

    /// <summary>窗口化模式下,按用户配置的目标宽度(受显示器高度约束)计算目标分辨率。</summary>
    /// <returns>窗口化目标分辨率(整数像素)。</returns>
    private IntVector2 GetWindowedScreenResolution()
    {
        var aspect = RainWorldOptions.screenResolutions[GameOptions.resolution];
        var maxResolution = Screen.currentResolution;
        //防止高度超过显示器高度
        var width = Mathf.Min(ModOptions.TargetWidth.Value, maxResolution.height * aspect.x / aspect.y);
        var height = width * aspect.y / aspect.x;
        return new IntVector2(Mathf.CeilToInt(width), Mathf.CeilToInt(height));
    }

    /// <summary>按当前目标分辨率更新渲染目标并调用 Screen.SetResolution。</summary>
    public void ApplyResolution()
    {
        var target = TargetResolution;
        var src = RainWorldOptions.screenResolutions[GameOptions.resolution];
        OnResolutionChanged(ref target, (int)src.x, (int)src.y);
        ScreenSetResolutionTrampoline(target.x, target.y, GameOptions.fullScreen);
    }
    

    /// <summary>
    /// 修改选项界面显示(OptionsMenu 构造 Hook):把当前实际分辨率标到选中的分辨率按钮上,
    /// 然后调用 <see cref="SpaceSaveFilesEvenly"/> 排版并生成本模组列控件。
    /// </summary>
    /// <param name="orig">原生 OptionsMenu 构造函数委托。</param>
    /// <param name="self">雨世界设置菜单实例。</param>
    /// <param name="manager">进程管理器。</param>
    private void OnOptionsMenuCtor(On.Menu.OptionsMenu.orig_ctor orig, OptionsMenu self, ProcessManager manager)
    {
        orig(self, manager);
        foreach (var btn in self.screenResolutionButtons)
        {
            if (!btn.AmISelected) continue;
            btn.menuLabel.text = $"{Screen.width} x {Screen.height} [{RainWorldOptions.aspectRatioStrings[btn.buttonArrayIndex]}]";
        }
        float x0 = SpaceSaveFilesEvenly(self);
        BuildGameMenuControls(self, x0);
    }
}