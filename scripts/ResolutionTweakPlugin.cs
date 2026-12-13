using BepInEx;
using Menu;
using RWCustom;
using UnityEngine;
using RainWorldOptions = Options;

namespace Tuanzi.ResolutionTweak;

[BepInPlugin("Tuanzi.ResolutionTweak", "ResolutionTweak", "2.1")]
public sealed partial class ResolutionTweakPlugin : BaseUnityPlugin
{
    public static ResolutionTweakPlugin Instance { get; private set; } = null!;
    private ResolutionOptions ModOptions { get; set; } = null!;
    private RainWorldOptions GameOptions { get; set; } = null!;
    
    private bool _initialized;
    /// <summary>是否已经应用过一次分辨率（配置读完后的那一次才算）。</summary>
    private bool _resolutionApplied;
    /// <summary>启动期守护：把引擎临时冒出来的全屏按回 Awake 时的窗口尺寸。</summary>
    private bool _startupGuard = true;
    private int _startupW = 1920;
    private int _startupH = 1080;
    /// <summary>
    /// Awake 时 Unity 建窗的实际状态。窗口配置=False、全屏配置=True。
    /// 启动期 setter 拦截只针对「本来就是窗口」的情况，避免把真·全屏配置按成窗口。
    /// </summary>
    private static bool _startupWasFullScreen;
    const float AspectRatioTolerance = 0.05f;

    /// <summary>
    /// 是否运行在 Steam Deck 上。雨世界本体在启动时用 Steam API 检测 Deck,
    /// 强制把分辨率设为 16:10 的 1229x768(resolution=4),因此本模组在 Deck 上
    /// 应以 16:10 渲染为准,避免被本体或用户配置切成其它比例再拉伸。
    /// </summary>
    private bool OnSteamDeck
    {
        get
        {
            if (RainWorldOptions.isOnSteamDeck) return true;
            // 反射兜底:不同版本字段名/可见性可能不同,读不到就当不是 Deck
            try
            {
                var f = typeof(RainWorldOptions).GetField("isOnSteamDeck",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                return f is { } && (bool)f.GetValue(null);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 当前应使用的目标分辨率:全屏时取最接近配置比例的显示器原生分辨率,窗口化时按目标宽度计算。
    /// Steam Deck 上无论全屏/窗口都强制 16:10(掌机内屏 1280x800)。
    /// </summary>
    public IntVector2 TargetResolution
    {
        get
        {
            if (GameOptions.fullScreen)
                return OnSteamDeck ? GetDeckFullScreenResolution() : GetBestFullScreenResolution();
            return GetWindowedScreenResolution();
        }
    }

    /// <summary>全屏时目标宽度由模组自动决定，配置界面的目标宽度控件应置灰。</summary>
    public bool TargetWidthIsAuto => GameOptions is not null && GameOptions.fullScreen;

    /// <summary>配置界面显示用：全屏时是自动算出的宽度，窗口时是玩家设置的值。</summary>
    public int EffectiveTargetWidth => TargetWidthIsAuto
        ? TargetResolution.x
        : (ModOptions?.TargetWidth.Value ?? 1920);

    // Unity事件
    /// <summary>BepInEx 启动入口:注册所有 Hook 并保存单例。</summary>
    private void Awake()
    {
        Instance = this;

        // 启动期守护的基准：Awake 时 Unity 已经按上次退出的状态建好窗口，
        // 实机是 2304x1296 窗口（正好是模组的目标分辨率）。之后引擎若临时
        // 把窗口改成全屏，Update() 里就用这个尺寸把它按回来。
        _startupW = Screen.width;
        _startupH = Screen.height;
        _startupWasFullScreen = Screen.fullScreen;
        // HelpingHand 的每帧分辨率钩子在 OnModsInit 之前就开始跑了，挂那么晚已经来不及。
        // 在 Awake 里就摘掉，pre-init 阶段不会再有 SetResolution / set_fullScreen 反复折腾。
        PatchHelpingHandCompatibility();

        On.Menu.OptionsMenu.ctor += OnOptionsMenuCtor;
        On.Menu.OptionsMenu.ValueOfSlider += OptionsMenuValueOfSlider;
        On.Menu.OptionsMenu.SliderSetValue += OptionsMenu_SliderSetValue;
        On.Menu.OptionsMenu.UpdateInfoText += OptionsMenuUpdateInfoText;
        On.Menu.OptionsMenu.Update += OnOptionsMenuUpdate;
        On.Menu.OptionsMenu.Singal += OptionsMenu_Singal;
        On.RainWorld.OnModsInit += OnRainWorldModsInit;
        // 选项文件异步加载完成后,本体 Options.OnLoadFinished 会直接写 Screen.fullScreen,
        // 绕过 Screen.SetResolution Hook 导致横向拉伸。Hook 它并在其后重新应用分辨率。
        On.Options.OnLoadFinished += OnOptionsLoadFinished;
    }

    /// <summary>卸载时取消所有 Hook 并释放着色器资源。</summary>
    private void OnDestroy()
    {
        ScreenSetResolutionDetour?.Dispose();
        FullScreenSetterDetour?.Dispose();
        FullScreenModeSetterDetour?.Dispose();
        if (ModOptions is not null)
        {
            ModOptions.ScalingMode.OnChange -= RebuildRenderPlan;
            ModOptions.Sharpness.OnChange -= RebuildRenderPlan;
        }
        On.RainWorld.OnModsInit -= OnRainWorldModsInit;
        On.Options.OnLoadFinished -= OnOptionsLoadFinished;
        On.Menu.OptionsMenu.ctor -= OnOptionsMenuCtor;
        On.Menu.OptionsMenu.ValueOfSlider -= OptionsMenuValueOfSlider;
        On.Menu.OptionsMenu.SliderSetValue -= OptionsMenu_SliderSetValue;
        On.Menu.OptionsMenu.UpdateInfoText -= OptionsMenuUpdateInfoText;
        On.Menu.OptionsMenu.Update -= OnOptionsMenuUpdate;
        On.Menu.OptionsMenu.Singal -= OptionsMenu_Singal;
        _idMoveHook?.Dispose();
        _idButtonHoverHook?.Dispose();
        _idAnalogHoverHook?.Dispose();
        CleanupScaler();
    }

    /// <summary>
    /// Hook 本体 <see cref="Options.OnLoadFinished"/>:选项文件异步加载完成后,本体会在此直接写
    /// <c>Screen.fullScreen = this.fullScreen</c>(绕过 Screen.SetResolution Hook),
    /// 在宽于配置比例的显示器上造成横向拉伸。故在 orig 之后重新应用目标分辨率把它顶回去。
    /// </summary>
    /// <param name="orig">原生 OnLoadFinished 委托。</param>
    /// <param name="self">雨世界 Options 实例。</param>
    private void OnOptionsLoadFinished(On.Options.orig_OnLoadFinished orig, Options self)
    {
        orig(self);
        // 玩家本来就是全屏配置时不需要守护（最终状态应为全屏），也不会误拦 setter。
        if (self.fullScreen) _startupGuard = false;
        // 异步加载路径的首次应用点：这里配置已经读完，fullScreen / resolution 都是最终值。
        // 无条件再应用一次仍然是必须的：本体 OnLoadFinished 里那句
        // Screen.fullScreen = this.fullScreen 是单独的属性赋值，只有
        // Screen.SetResolution(w, h, fullScreen) 才能可靠保证最终状态与横向拉伸都被纠正。
        // 不要把它改成「已经应用过就跳过」——之前那样做正是「不论配置如何都全屏」的原因。
        if (!_initialized) return;
        ApplyResolution();
    }

    /// <summary>初始化入口(OnModsInit Hook):绑定配置、初始化着色器并应用分辨率。</summary>
    /// <param name="orig">原生 OnModsInit 委托。</param>
    /// <param name="self">雨世界 RainWorld 实例。</param>
    private void OnRainWorldModsInit(On.RainWorld.orig_OnModsInit orig, RainWorld self)
    {
        orig(self);
        // var field = typeof(RainWorld).GetField("dlcsInstalled");
        // List<string> dlcs = ["downpour", "watcher"];
        // field.SetValue(self,dlcs);
        GameOptions = self.options;
        // 配置是异步挂载的（Options.LoadOptions → UserData.Mount）。没读完时
        // Options.windowed 还是默认的 false，于是 GameOptions.fullScreen == true。
        // 旧实现在这里无条件 ApplyResolution()，等于拿「默认全屏」先把窗口配置
        // 设成全屏，等 OnLoadFinished 读完配置再切回来 —— 启动时「全屏闪一下」
        // 的真正来源。所以配置没读完就完全不应用，把首次应用交给加载完成回调。
        bool optionsReadyAtInit = GameOptions.optionsLoaded;
        // OnModsInit may run again when mods are reapplied. Do not leave callbacks on the old OI.
        if (ModOptions is not null)
        {
            ModOptions.ScalingMode.OnChange -= RebuildRenderPlan;
            ModOptions.Sharpness.OnChange -= RebuildRenderPlan;
        }
        MachineConnector.SetRegisteredOI("Tuanzi.ResolutionTweak",ModOptions = new ResolutionOptions() );
        // 配置项的值一变更就重算渲染计划（Remix 页、游戏内下拉、清晰度滑块、外部改配置都走 Value setter）
        ModOptions.ScalingMode.OnChange += RebuildRenderPlan;
        ModOptions.Sharpness.OnChange += RebuildRenderPlan;
        InitializeScaler();
        RebuildRenderPlan(); // 着色器加载完成后定一次初始计划        PatchInputDisplayCompatibility();
        PatchHelpingHandCompatibility(); // 兜底：若 HelpingHand 晚于我们加载，Awake 那次没摘到
        _initialized = true;
        // 同步加载路径（无云存档 / 回退）：配置在 OnModsInit 之前已读完，这里读到的是
        // 最终值，可以立刻应用一次；放在 _initialized 之后，OnResolutionChanged 才会
        // 真正写入 _screenW。异步路径则完全跳过，等 OnOptionsLoadFinished。
        if (optionsReadyAtInit) ApplyResolution();
        RefreshScalerReady(); // _initialized 是就绪布尔的最后一块拼图
        var startupTarget = TargetResolution;
        Logger.LogInfo($"✅ ResolutionTweak initialized: fullScreen={GameOptions.fullScreen}, " +
                       $"target={startupTarget.x}x{startupTarget.y}, " +
                       $"config={ModOptions.ScalingMode.Value}, renderMode={_renderMode}");
    }

    /// <summary>Steam Deck 原生屏幕比例(1280x800 = 16:10)。</summary>
    private const float DeckAspect = 1280f / 800f;

    /// <summary>全屏模式下,取与游戏所选比例匹配的显示器分辨率(避免拉伸)。</summary>
    /// <returns>推荐的全屏分辨率;无可用分辨率时退回 1920x1080。</returns>
    private IntVector2 GetBestFullScreenResolution()
    {
        var selected = RainWorldOptions.screenResolutions[GameOptions.resolution];
        var fallback = new IntVector2((int)selected.x, (int)selected.y);
        var resolutions = Screen.resolutions;
        if (resolutions.Length == 0) return fallback;

        // 全屏宽度全自动：取显示器支持的、与游戏所选比例一致的最大显示模式，
        // 像素数相同时优先更高刷新率。旧实现是「取循环里最后一个匹配项」，
        // 在多刷新率列表下可能选到较小分辨率；玩家也不需要再手动设目标宽度。
        float aspectRatio = selected.x / selected.y;
        var best = new IntVector2(0, 0);
        int bestRefresh = -1;
        foreach (var res in resolutions)
        {
            float aspect = (float)res.width / res.height;
            if (Mathf.Abs(aspect - aspectRatio) >= AspectRatioTolerance) continue;
            long area = (long)res.width * res.height;
            long bestArea = (long)best.x * best.y;
            if (area > bestArea || (area == bestArea && res.refreshRate > bestRefresh))
            {
                best = new IntVector2(res.width, res.height);
                bestRefresh = res.refreshRate;
            }
        }
        return best.x > 0 ? best : fallback;
    }

    /// <summary>
    /// Steam Deck 专用:全屏强制 16:10,取显示器支持的最大 16:10 模式放大;
    /// 无同比例模式(如接 16:9 电视)时按 16:10 从显示器高度派生。
    /// </summary>
    private IntVector2 GetDeckFullScreenResolution()
    {
        const float aspect = DeckAspect;
        var best = new IntVector2(0, 0);
        foreach (var res in Screen.resolutions)
        {
            var resAspect = (float)res.width / res.height;
            if (Mathf.Abs(resAspect - aspect) >= AspectRatioTolerance) continue;
            if (res.width * res.height > best.x * best.y)
                best = new IntVector2(res.width, res.height);
        }
        if (best.x > 0) return best;

        var cur = Screen.currentResolution;
        if (cur.width > 0 && cur.height > 0)
            return new IntVector2((int)(cur.height * aspect + 0.5f), cur.height);
        return new IntVector2((int)(800f * aspect), 800);
    }

    /// <summary>窗口化模式下,按用户配置的目标宽度(受显示器高度约束)计算目标分辨率。</summary>
    /// <returns>窗口化目标分辨率(整数像素)。</returns>
    private IntVector2 GetWindowedScreenResolution()
    {
        // 渲染比例:Steam Deck 上强制 16:10,否则取游戏当前所选比例
        float aspect = OnSteamDeck ? DeckAspect : RainWorldOptions.screenResolutions[GameOptions.resolution].x / RainWorldOptions.screenResolutions[GameOptions.resolution].y;
        var maxResolution = Screen.currentResolution;
        //防止高度超过显示器高度
        var width = Mathf.Min(ModOptions.TargetWidth.Value, maxResolution.height * aspect);
        var height = width / aspect;
        return new IntVector2(Mathf.CeilToInt(width), Mathf.CeilToInt(height));
    }

    /// <summary>按当前目标分辨率更新渲染目标并调用 Screen.SetResolution。</summary>
    public void ApplyResolution()
    {
        var target = TargetResolution;
        var src = RainWorldOptions.screenResolutions[GameOptions.resolution];
        OnResolutionChanged(ref target, (int)src.x, (int)src.y);
        ScreenSetResolutionTrampoline(target.x, target.y, GameOptions.fullScreen);
        _resolutionApplied = true;
        _startupGuard = false; // 模组已按真实配置定下最终状态，守护任务结束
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
        // 旧菜单已销毁,丢掉旧的控件引用(避免 Update Hook 继续改已移除的控件)
        _gameMenuTargetWidthUpdown = null;
        _gameMenuTargetWidthLabel = null;
        _lastWidthAutoState = null;
        foreach (var btn in self.screenResolutionButtons)
        {
            if (!btn.AmISelected) continue;
            btn.menuLabel.text = $"{Screen.width} x {Screen.height} [{RainWorldOptions.aspectRatioStrings[btn.buttonArrayIndex]}]";
        }
        float x0 = SpaceSaveFilesEvenly(self);
        BuildGameMenuControls(self, x0);
    }
}