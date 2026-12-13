using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using MonoMod.RuntimeDetour;
using RWCustom;
using Tuanzi.Utils;
using UnityEngine;
using UnityEngine.UI;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    // Scaler 字段
    private Shader? _shader;
    private Material? _material;
    private RawImage _cameraImage;
    private RenderTexture? _finalRT;
    private Rect _cachedUvRect = new(0, 0, 1, 1);
    private float _invScreenW = 1f;
    private float _invScreenH = 1f;
    private int _lastRTW = -1;
    private int _lastRTH = -1;
    private int _screenW;
    private int _screenH;
    private RenderTexture? _lastSourceRT;

    // RotSprite（像素边缘预测 模式）片段着色器管线
    private Material? _rotMaterial;

    // 5-Tap（Hyllian 十字五点，Wuppo 同款）。
    // 必须先输出 2× 中间图再交给 RawImage 拉伸 —— 与「像素边缘预测」同一套 2× 管线。
    // 不能单趟直接放大到屏幕：屏幕/源通常不是整数倍（如 1.686×），此时四个邻点
    // 与中心点落在同一个源 texel 内，权重全为 0，输出 = 中心色 = nearest。
    // 不需要任何 uniform：采样偏移在 shader 里是编译期常数。
    private Material? _fiveTapMaterial;

    // 像素边缘预测 模式的两张中间图：
    //   _fixRT  —— fixup 一遍的 W×H 产物（Point 采样）；
    //   _rotRT  —— Scale2x 一遍的 2× 产物（Point 采样，由 RawImage 拉伸到屏幕）
    private RenderTexture? _fixRT;
    private RenderTexture? _rotRT;
    private int _rotSrcW;
    private int _rotSrcH;
    private bool _lastEdgePred;
    private bool _warnedNoEdgePred;
    private bool _warnedNoFiveTap;
    private int _materialSrcW = -1;
    private int _materialSrcH = -1;

    // ===== 渲染模式：配置变更时算一次并缓存，逐帧路径零判空、零分支 =====
    /// <summary>
    /// Unavailable = 还没就绪（不接管渲染，本体原样输出）；
    /// Passthrough = 错误短路态（材质缺失 / 计划异常），只用无材质 Blit，不依赖任何 shader；
    /// 其余三个是玩家可选的正常模式。
    /// </summary>
    private enum RenderMode { Unavailable, Passthrough, Nearest, Smooth, EdgePred, FiveTap }
    private RenderMode _renderMode = RenderMode.Unavailable;

    /// <summary>模式对应的 Blit 委托；由 ApplyRenderMode 的 switch 一次选定。</summary>
    private System.Action<RenderTexture> _blit = null!;
    private bool _blitUses2x;
    private FilterMode _blitSourceFilter;

    // 计划阶段固化的引用：只在配置变更 / 纹理重建时赋值，逐帧 Blit 直接取用，
    // Update 与三条 Blit 路径里不再有任何材质、纹理判空（连 null! 都不需要）。
    private Material _planMaterial = null!;      // 仅 Nearest / Smooth 有效
    private Material _planRotMaterial = null!;   // 仅 EdgePred 有效
    private Material _planFiveTapMaterial = null!; // 仅 FiveTap 有效
    private RenderTexture _planTarget = null!;   // 所有可渲染模式共用的最终输出纹理
    private RenderTexture _planFix = null!;      // 仅 EdgePred 的 fixup 中间图

    /// <summary>
    /// 逐帧路径的唯一总开关：初始化完成 / 相机图就绪 / 分辨率已应用 / 模式可用，
    /// 四个条件折叠成一个布尔，只在状态真正变化的点重算，Update 只读一次。
    /// </summary>
    private bool _scalerReady;

    private void RefreshScalerReady() =>
        _scalerReady = _initialized && _cameraImage && _screenW > 0 &&
                       _renderMode != RenderMode.Unavailable && _blit is not null;

    // 诊断信息：记录当前实际加载的 bundle，供游戏内判断是否部署了旧包
    private string _bundlePath = "";
    private long _bundleSize;
    private System.DateTime _bundleTime;
    private static readonly int SrcW = Shader.PropertyToID("_SrcW");
    private static readonly int SrcH = Shader.PropertyToID("_SrcH");

    // 静态反射和Hook字段
    private static readonly Action<Vector3> MousePositionSetter;
    private static readonly Func<Futile, RawImage> CameraImageGetter;
    private static readonly int SourceResolution = Shader.PropertyToID("_SourceResolution");
    private static readonly int PerPixel = Shader.PropertyToID("_TexelsPerPixel");
    private static readonly Action<int, int, bool> ScreenSetResolutionTrampoline;
    private static readonly NativeDetour ScreenSetResolutionDetour;

    // Screen.fullScreen / Screen.fullScreenMode 是属性赋值，不走 SetResolution 重载，
    // 本体 Options.OnLoadFinished 末尾正是用这种方式切换全屏。给它们也装上 detour，
    // 启动期把窗口配置误设成全屏的赋值才会被拦住。
    private static Action<bool>? FullScreenSetterTrampoline;
    private static NativeDetour? FullScreenSetterDetour;
    private static Action<FullScreenMode>? FullScreenModeSetterTrampoline;
    private static NativeDetour? FullScreenModeSetterDetour;

    /// <summary>
    /// 统一的静态构造函数:用反射初始化 Futile 私有字段访问器,并 Hook 三种分辨率入口。
    /// </summary>
    static ResolutionTweakPlugin()
    {
        // 反射初始化
        typeof(Futile).GetField("_mousePosition", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateStaticAccessor(out _, out MousePositionSetter);
        typeof(Futile).GetField("_cameraImage", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateAccessor(out CameraImageGetter, out _);

        // Hook初始化
        ScreenSetResolutionDetour = new Action<int, int, bool>(HookScreenSetResolution)
            .HookToStatic(new Action<int, int, bool>(Screen.SetResolution).Method, out ScreenSetResolutionTrampoline);

        // 属性 setter 的 detour 失败不应拖垮整个插件，单独 try/catch。
        try
        {
            var fs = typeof(Screen).GetProperty(nameof(Screen.fullScreen),
                BindingFlags.Public | BindingFlags.Static)?.SetMethod;
            if (fs != null)
            {
                Action<bool> trampoline;
                FullScreenSetterDetour = new Action<bool>(HookFullScreenSetter)
                    .HookToStatic(fs, out trampoline);
                FullScreenSetterTrampoline = trampoline;
            }
        }
        catch (System.Exception) { FullScreenSetterTrampoline = null; }

        try
        {
            var fsm = typeof(Screen).GetProperty(nameof(Screen.fullScreenMode),
                BindingFlags.Public | BindingFlags.Static)?.SetMethod;
            if (fsm != null)
            {
                Action<FullScreenMode> trampoline;
                FullScreenModeSetterDetour = new Action<FullScreenMode>(HookFullScreenModeSetter)
                    .HookToStatic(fsm, out trampoline);
                FullScreenModeSetterTrampoline = trampoline;
            }
        }
        catch (System.Exception) { FullScreenModeSetterTrampoline = null; }
    }

    /// <summary>启动期（OnModsInit 之前）拦住把窗口配置误设成全屏的属性赋值。</summary>
    private static void HookFullScreenSetter(bool value)
    {
        // 只拦「启动时本来是窗口」的情况；真·全屏配置必须放行，
        // 否则会出现「窗口闪一下再全屏」，并把 FullScreenMode 破坏成 Windowed。
        if (value && !_startupWasFullScreen && Instance != null && !Instance._initialized)
            value = false;
        FullScreenSetterTrampoline?.Invoke(value);
    }

    /// <summary>同上，覆盖 FullScreenMode 枚举版本的赋值。</summary>
    private static void HookFullScreenModeSetter(FullScreenMode mode)
    {
        if (mode != FullScreenMode.Windowed && !_startupWasFullScreen &&
            Instance != null && !Instance._initialized)
            mode = FullScreenMode.Windowed;
        FullScreenModeSetterTrampoline?.Invoke(mode);
    }

    /// <summary>初始化着色器管线:取得 Futile 相机 RawImage,并加载 shader bundle。</summary>
    private void InitializeScaler()
    {
        if (_initialized) return;
        var futile = Futile.instance;
        if (!futile) return;
        _cameraImage = CameraImageGetter(futile);
        if (!_cameraImage) return;
        LoadShader();
    }

    /// <summary>从 mod 目录 shaders 子目录加载对应平台的 AssetBundle 并创建缩放材质。</summary>
    private void LoadShader()
    {
        try
        {
            var dllFolder = System.IO.Path.GetDirectoryName(GetType().Assembly.Location);
            if (string.IsNullOrEmpty(dllFolder)) throw new DirectoryNotFoundException("Dll directory not found");

            var modFolder = System.IO.Path.GetDirectoryName(dllFolder);
            if (string.IsNullOrEmpty(modFolder)) throw new DirectoryNotFoundException("Mod folder not found");

            var platformFile = GetPlatformFile();
            var bundlePath = System.IO.Path.Combine(modFolder, "shaders", platformFile);
            if (!System.IO.File.Exists(bundlePath))
            {
                Logger.LogWarning($"Shader bundle not found: {bundlePath}");
                return;
            }

            // 记录 bundle 信息：之后任何「kernel 缺失」类告警都能带上它，
            // 一眼看出游戏加载的到底是哪个文件、是不是旧包。
            var bundleFile = new System.IO.FileInfo(bundlePath);
            _bundlePath = bundleFile.FullName;
            _bundleSize = bundleFile.Length;
            _bundleTime = bundleFile.LastWriteTime;

            var bundle = AssetBundle.LoadFromFile(bundlePath);
            if (!bundle)
            {
                Logger.LogWarning($"Failed to load bundle: {bundlePath}");
                return;
            }

            _shader = bundle.LoadAsset<Shader>("assets/shaders/pixelperfectsmooth.shader");

            // RotSprite 片段着色器（像素边缘预测 模式）。bundle 里没有或设备不支持时
            // 静默降级到像素完美平滑，不影响其他模式。普通 Shader 不再有 ComputeShader
            // 的平台变体/内核查找坑，也不需要 supportsComputeShaders 硬件门槛。
            var rotShader = bundle.LoadAsset<Shader>("assets/shaders/rotsprite.shader");
            if (rotShader && rotShader.isSupported)
            {
                _rotMaterial = new Material(rotShader);
                Logger.LogInfo(
                    "✅ RotSprite shader loaded. " +
                    $"[Pass0 fixup + Pass1 scale2x, " +
                    $"{_bundlePath} {_bundleSize}B {_bundleTime:yyyy-MM-dd HH:mm}]");
            }
            else
            {
                Logger.LogInfo(
                    "RotSprite shader unavailable: " +
                    $"loaded={rotShader != null}, supported={(rotShader?.isSupported ?? false)} " +
                    $"[graphicsDevice={SystemInfo.graphicsDeviceType} " +
                    $"{SystemInfo.graphicsDeviceVersion}] " +
                    "请确认 bundle 是用 BuildTarget.StandaloneWindows64 构建的。");
            }

            // 5-Tap：单趟重建到 2× 中间图（与 RotSprite 共用 2× 管线），缺失时降级。
            var fiveTapShader = bundle.LoadAsset<Shader>("assets/shaders/5-tap.shader");
            if (fiveTapShader && fiveTapShader.isSupported)
            {
                _fiveTapMaterial = new Material(fiveTapShader);
                Logger.LogInfo($"✅ 5-Tap shader loaded. [{_bundlePath} {_bundleSize}B {_bundleTime:yyyy-MM-dd HH:mm}]");
            }
            else
            {
                Logger.LogInfo(
                    "5-Tap shader unavailable: " +
                    $"loaded={fiveTapShader != null}, supported={(fiveTapShader?.isSupported ?? false)} " +
                    "[bundle 里没有就说明打的是旧包，需要在 Unity 里重新 Build AssetBundles]");
            }

            bundle.Unload(false);

            if (!_shader || !_shader.isSupported)
            {
                Logger.LogWarning(
                    $"Shader not supported " +
                    $"[graphicsDevice={SystemInfo.graphicsDeviceType} " +
                    $"{SystemInfo.graphicsDeviceVersion}] " +
                    "请确认 bundle 是用 BuildTarget.StandaloneWindows64 构建的。");
                _shader = null;
                return;
            }

            _material = new Material(_shader);
            Logger.LogInfo($"✅ Shader loaded from: {bundlePath}");
        }
        catch (PlatformNotSupportedException)
        {
            Logger.LogWarning("Shader not supported in this platform.");
        }
        catch (System.Exception ex)
        {
            Logger.LogError($"❌ LoadShader error: {ex.Message}");
        }
    }

    /// <summary>根据当前运行平台返回 shader bundle 文件名("windows"/"linux")。</summary>
    /// <returns>平台对应文件名。</returns>
    /// <exception cref="PlatformNotSupportedException">当前平台不支持本模组。</exception>
    private string GetPlatformFile()
    {
        switch (Application.platform)
        {
            case RuntimePlatform.WindowsPlayer:
            case RuntimePlatform.WindowsEditor:
                return "windows";
            case RuntimePlatform.LinuxPlayer:
            case RuntimePlatform.LinuxEditor:
                return "linux";
            default:
                Logger.LogWarning($"Unsupported platform: {Application.platform}");
                throw new PlatformNotSupportedException();
        }
    }

    /// <summary>释放最终渲染纹理与缩放材质资源。</summary>
    private void CleanupScaler()
    {
        _renderMode = RenderMode.Unavailable;
        _scalerReady = false;
        if (_cameraImage && Futile.screen != null)
        {
            _cameraImage.texture = Futile.screen.renderTexture;
            Futile.instance?.UpdateCameraPosition();
        }
        ReleaseFinalRT();
        ReleaseRotRT();

        if (_material)
        {
            Destroy(_material);
            _material = null;
        }
        _shader = null;
        if (_rotMaterial)
        {
            Destroy(_rotMaterial);
            _rotMaterial = null;
        }
        if (_fiveTapMaterial)
        {
            Destroy(_fiveTapMaterial);
            _fiveTapMaterial = null;
        }
    }

    private static void DestroyRenderTarget(RenderTexture? rt)
    {
        if (rt == null) return;
        rt.Release();
        if (Application.isPlaying) Destroy(rt);
        else DestroyImmediate(rt);
    }

    private void ReleaseFinalRT()
    {
        if (_finalRT)
        {
            DestroyRenderTarget(_finalRT);
            _finalRT = null;
        }
        _lastRTW = -1;
        _lastRTH = -1;
    }

    private void ReleaseRotRT()
    {
        if (_rotRT)
        {
            DestroyRenderTarget(_rotRT);
            _rotRT = null;
        }
        if (_fixRT)
        {
            DestroyRenderTarget(_fixRT);
            _fixRT = null;
        }
        _rotSrcW = 0;
        _rotSrcH = 0;
    }

    /// <summary>分辨率变化时更新逆缩放系数，并按当前模式准备渲染目标。</summary>
    /// <param name="resolution">目标分辨率(引用传入,用于更新渲染目标尺寸)。</param>
    /// <param name="srcW">源(当前)屏幕宽度。</param>
    /// <param name="srcH">源(当前)屏幕高度。</param>
    public void OnResolutionChanged(ref IntVector2 resolution, int srcW, int srcH)
    {
        // Unavailable 是唯一不接管渲染的模式（启动未完成 / 已卸载），其余模式都要应用分辨率。
        if (!_initialized || _renderMode == RenderMode.Unavailable) return;

        _invScreenW = 1f / resolution.x;
        _invScreenH = 1f / resolution.y;
        _screenW = resolution.x;
        _screenH = resolution.y;
        _cachedUvRect = new Rect(0f, 0f, 1f, 1f);

        EnsureModeTextures(_screenW, _screenH, srcW, srcH);
        RefreshScalerReady();
    }

    /// <summary>
    /// 按当前缩放模式准备渲染目标：
    /// 像素边缘预测 → 2× 源图的 <see cref="_rotRT"/>（Point 采样，交给 RawImage 拉伸）；
    /// 其余模式   → 屏幕尺寸的 <see cref="_finalRT"/>（材质 Blit 写入）。
    /// 模式或尺寸变化时自动重建，并立即接管 RawImage 引用避免黑帧。
    /// </summary>
    private bool EnsureModeTextures(int screenW, int screenH, int srcW, int srcH)
    {
        // 模式切换：旧路径的 RT 在这里释放，紧接着同一帧重建新路径的 RT，不出黑帧。
        bool grain2x = _blitUses2x;
        if (grain2x != _lastEdgePred)
        {
            _lastEdgePred = grain2x;
            if (grain2x) ReleaseFinalRT();
            else ReleaseRotRT();
        }
        if (grain2x) return EnsureRotRT(srcW, srcH, _renderMode == RenderMode.EdgePred);

        // 是否需要材质、以及材质是谁，都由计划决定；这里只管源尺寸变化时的 uniform。
        if ((_renderMode is RenderMode.Nearest or RenderMode.Smooth) &&
            (srcW != _materialSrcW || srcH != _materialSrcH))
        {
            _planMaterial.SetVector(SourceResolution, new Vector4(srcW, srcH));
            _materialSrcW = srcW;
            _materialSrcH = srcH;
        }

        if (_finalRT && (screenW != _lastRTW || screenH != _lastRTH))
        {
            ReleaseFinalRT();
        }

        if (!_finalRT)
        {
            var finalRT = new RenderTexture(screenW, screenH, 0)
            {
                filterMode = FilterMode.Bilinear,
                // 像素边缘预测 模式要往 2× 图里写，必须开随机写入
                enableRandomWrite = true
            };
            finalRT.Create();
            _finalRT = finalRT;
            //立即接管UI引用,避免旧RT释放后RawImage还指着它闪现黑帧
            if (_cameraImage) _cameraImage.texture = finalRT;
            _lastRTW = screenW;
            _lastRTH = screenH;
            _planTarget = finalRT;
        }
        return true;
    }

    /// <summary>
    /// 确保 2× 源图的输出纹理就绪（Point 采样，交给 RawImage 拉伸到屏幕）。
    /// 像素边缘预测 需要额外的 W×H fixup 中间图；5-Tap 是单趟重建，不需要。
    /// </summary>
    private bool EnsureRotRT(int srcW, int srcH, bool needFix)
    {
        if (_rotRT && _rotSrcW == srcW && _rotSrcH == srcH && (!needFix || _fixRT)) return true;

        ReleaseRotRT();

        long w = (long)srcW * 2;
        long h = (long)srcH * 2;
        if (w > SystemInfo.maxTextureSize || h > SystemInfo.maxTextureSize)
        {
            Logger.LogWarning(
                $"2× 图 {w}×{h} 超过 maxTextureSize={SystemInfo.maxTextureSize}，" +
                "像素边缘预测 模式不可用。");
            return false;
        }

        // 5-Tap 只需要 2× 图；RotSprite 还需要一张 W×H 的 fixup 中间图。
        var rotRT = new RenderTexture((int)w, (int)h, 0, RenderTextureFormat.ARGB32)
        {
            filterMode = FilterMode.Point,
            useMipMap = false
        };
        rotRT.Create();
        _rotRT = rotRT;
        _rotSrcW = srcW;
        _rotSrcH = srcH;
        // 重建后立刻把强类型引用固化进计划，逐帧 Blit 不再碰可空字段。
        _planTarget = rotRT;

        if (needFix)
        {
            // fixup 中间图（W×H，Point 采样，纯整数存储，逐位无损）。
            // 显式 ARGB32：fixup 值都是整数（byte 或整数平均），8 位回读无精度损失，
            // 保证 Pass0→Pass1 之间逐位等价。
            var fixRT = new RenderTexture(srcW, srcH, 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Point,
                useMipMap = false
            };
            fixRT.Create();
            _fixRT = fixRT;
            _planFix = fixRT;
            // _SrcW/_SrcH 只随源尺寸变化：建图时写一次，旧实现每帧写两次。
            // 必须在 needFix 分支内 —— 只选过 5-Tap 时 _planRotMaterial 还是 null。
            _planRotMaterial.SetInt(SrcW, srcW);
            _planRotMaterial.SetInt(SrcH, srcH);
        }
        //立即接管UI引用,避免旧RT释放后RawImage还指着它闪现黑帧
        if (_cameraImage) _cameraImage.texture = rotRT;

        // 最近邻重采样倍率：>1 会丢像素，<1 是放大，1 附近最理想
        float sx = _screenW > 0 ? w / (float)_screenW : 0f;
        float sy = _screenH > 0 ? h / (float)_screenH : 0f;
        string tag = needFix ? "RotSprite x2" : "5-Tap x2";
        Logger.LogInfo(
            $"[{tag}] 源 {srcW}×{srcH} → 2× 图 {w}×{h}，" +
            $"屏幕 {_screenW}×{_screenH}，最近邻 ×{sx:F3}/×{sy:F3}" +
            "(≈1 最佳；>1 丢像素、<1 放大，均会颗粒不均)。");
        return true;
    }

    /// <summary>
    /// 由 ScalingMode / Sharpness 的 <c>Configurable&lt;T&gt;.OnChange</c> 驱动：
    /// 先判定并缓存一个 <see cref="RenderMode"/>，再用一次 switch 把委托、材质、
    /// 采样模式、uniform、2× 标志全部定好。配置读取、字符串比较、材质判空全部
    /// 离开逐帧路径。材质缺失或计划本身出错时短路到 Passthrough（无 shader），
    /// 不会把逐帧路径留在半初始化状态。渲染数学与 Blit 参数保持原样，输出逐位等价。
    /// </summary>
    private void RebuildRenderPlan()
    {
        try
        {
            if (ModOptions is null)
            {
                ApplyRenderMode(RenderMode.Unavailable, null, null, null, false);
                return;
            }

            string mode = ModOptions.ScalingMode.Value;
            var material = _material;
            var rotMaterial = _rotMaterial;
            var fiveTapMaterial = _fiveTapMaterial;
            bool edgePred = string.Equals(mode, ResolutionOptions.ModeEdgePred, StringComparison.OrdinalIgnoreCase);
            bool smooth = string.Equals(mode, ResolutionOptions.ModeSmooth, StringComparison.OrdinalIgnoreCase);
            bool fiveTap = string.Equals(mode, ResolutionOptions.ModeFiveTap, StringComparison.OrdinalIgnoreCase);

            RenderMode next;
            if (edgePred && rotMaterial != null) next = RenderMode.EdgePred;
            else if (fiveTap && fiveTapMaterial != null) next = RenderMode.FiveTap;
            else if (material is null) next = RenderMode.Passthrough; // 缺 shader → 错误短路态
            else if (smooth) next = RenderMode.Smooth;
            else next = RenderMode.Nearest; // 含「选了 EdgePred / 5-Tap 但 bundle 缺对应 shader」的退化

            if (fiveTap && fiveTapMaterial == null) WarnMissingFiveTap();

            ApplyRenderMode(next, material, rotMaterial, fiveTapMaterial, edgePred);
        }
        catch (System.Exception ex)
        {
            Logger.LogError($"❌ RebuildRenderPlan failed, short-circuit to Passthrough: {ex}");
            ApplyRenderMode(RenderMode.Passthrough, null, null, null, false);
        }
    }

    /// <summary>一次 switch 把模式解成逐帧可直接执行的参数；只在配置 / 着色器变更时跑。</summary>
    private void ApplyRenderMode(RenderMode mode, Material? material, Material? rotMaterial,
                                 Material? fiveTap, bool edgePred)
    {
        _renderMode = mode;
        _blitUses2x = false;
        _blitSourceFilter = FilterMode.Point;

        switch (mode)
        {
            case RenderMode.EdgePred:
                _planRotMaterial = rotMaterial!;
                _blitUses2x = true;
                _blit = BlitRotSprite;
                break;

            case RenderMode.FiveTap:
                _planFiveTapMaterial = fiveTap!;
                // 和 EdgePred 一样先出 2× 中间图，再由 RawImage 点采样拉伸。
                // 这是算法成立的前提：5-Tap 的邻点偏移只有 1/3 texel，
                // 只有在整数倍（2×）光栅化时才稳定跨 texel 边界。
                _blitUses2x = true;
                _blit = BlitFiveTap;
                break;

            case RenderMode.Smooth:
                _planMaterial = material!;
                _planMaterial.SetFloat(PerPixel, ModOptions.Sharpness.Value);
                _blitSourceFilter = FilterMode.Bilinear;
                _blit = BlitMaterial;
                break;

            case RenderMode.Nearest:
                _planMaterial = material!;
                // _TexelsPerPixel = 0 时 shader 恰好取像素中心，等价于点采样
                _planMaterial.SetFloat(PerPixel, 0f);
                if (edgePred && !_warnedNoEdgePred) WarnMissingRotSprite();
                _blit = BlitMaterial;
                break;

            case RenderMode.Passthrough:
                // 错误态：无材质、无 uniform，纯 Blit，不依赖任何着色器仍能出画面。
                _blit = BlitPassthrough;
                break;

            default:
                // Unavailable：不接管渲染，本体原样输出
                _blit = null!;
                break;
        }

        RefreshScalerReady();
    }

    private void WarnMissingRotSprite()
    {
        _warnedNoEdgePred = true;
        Logger.LogWarning(
            "已选择「像素边缘预测」，但当前 bundle 缺少 RotSprite 着色器，已回退到像素完美平滑。\n" +
            $"  bundle  : {_bundlePath}\n" +
            $"            {_bundleSize} B，写入时间 {_bundleTime:yyyy-MM-dd HH:mm}\n" +
            "  这说明游戏加载的是旧 bundle（或部署时复制错了文件）。修复步骤：\n" +
            "  1) Unity 菜单 Assets/Build AssetBundles (Windows)，产物在 <工程>/ABOutput/windows\n" +
            "     （脚本会自动导出到模组工程 assets/shaders/windows）\n" +
            "  2) 模组工程 dotnet build 刷新部署目录\n" +
            "  3) 复制 artifacts/bin/ResolutionTweak/release_win-x86/mod/ResolutionTweak/*\n" +
            "     到 <游戏>/BepInEx/plugins/ResolutionTweak/，重启游戏");
    }

    /// <summary>
    /// 选了「5-Tap」但 bundle 里没有对应 shader 时提示一次（之后静默，避免刷屏）。
    /// 与 RotSprite 不同，5-Tap 只有一趟重建、缺了只会退化成最近邻，
    /// 不会黑屏，所以只警告一次。
    /// </summary>
    private void WarnMissingFiveTap()
    {
        if (_warnedNoFiveTap) return;
        _warnedNoFiveTap = true;
        Logger.LogWarning(
            "已选择「5-Tap」，但当前 bundle 缺少 5-tap.shader，已回退。\n" +
            $"  bundle : {_bundlePath}\n" +
            $"           {_bundleSize} B，写入时间 {_bundleTime:yyyy-MM-dd HH:mm}\n" +
            "  修复：Unity 菜单 Assets/Build AssetBundles (Windows) 重新打包，\n" +
            "        脚本会自动导出到模组工程 assets/shaders/windows，再 dotnet build 部署。");
    }

    /// <summary>每帧执行:按预先算好的渲染计划把雨世界渲染纹理送到最终纹理并显示。</summary>
    [MethodImpl((MethodImplOptions)512)] // 激进优化
    private void Update()
    {
        // 启动期守护：只在「启动时本来是窗口」时按住全屏。全屏配置下
        // _startupWasFullScreen=True，这段完全不生效，避免误伤。
        if (_startupGuard && !_startupWasFullScreen && Screen.fullScreen)
            ScreenSetResolutionTrampoline(_startupW, _startupH, false);

        // 唯一的总开关：四个条件已在状态变更点折叠成 _scalerReady。
        // 模式、材质、采样、uniform、纹理引用全部由计划缓存，逐帧不再判断。
        if (!_scalerReady)
        {
            // 启动兜底：万一 OnLoadFinished 没走到，也要在配置读完后应用一次。
            // 条件带 GameOptions.optionsLoaded，绝不会用默认 fullScreen=true 误设全屏。
            // ready 之后这段完全不再执行，稳态零开销。
            if (_initialized && !_resolutionApplied && GameOptions.optionsLoaded)
                ApplyResolution();
            return;
        }

        var screen = Futile.screen!;
        var sourceRT = screen.renderTexture;
        // 源 RT 为空或被本体重建(分辨率切换)时都只更新引用并跳帧：
        // 避免用失效引用 Blit 出黑一帧，也把两个判断合成一个分支。
        if (!sourceRT || sourceRT != _lastSourceRT)
        {
            _lastSourceRT = sourceRT;
            return;
        }

        // 只在尺寸变化时重建 RT；返回 true 即保证计划里固化的纹理引用有效。
        if (!EnsureModeTextures(_screenW, _screenH, sourceRT.width, sourceRT.height))
        {
            _cameraImage.texture = sourceRT;
            return;
        }

        _blit(sourceRT);
        _cameraImage.texture = _planTarget;
        _cameraImage.uvRect = _cachedUvRect;

        // 修正鼠标位置（世界/输入模组继续读取 Futile 原生坐标系）。
        var rawMouse = Input.mousePosition;
        MousePositionSetter(new Vector3(
            Mathf.Clamp01(rawMouse.x * _invScreenW) * screen.pixelWidth,
            Mathf.Clamp01(rawMouse.y * _invScreenH) * screen.pixelHeight));
    }

    /// <summary>错误短路态:无材质纯 Blit，与旧兜底逐位一致，零 shader 依赖。</summary>
    private void BlitPassthrough(RenderTexture sourceRT)
    {
        sourceRT.filterMode = FilterMode.Bilinear;
        RenderTexture.active = null;
        Graphics.Blit(sourceRT, _planTarget);
        RenderTexture.active = null;
    }

    /// <summary>最近邻 / 像素完美平滑：采样模式与 uniform 已在计划里定好。</summary>
    private void BlitMaterial(RenderTexture sourceRT)
    {
        sourceRT.filterMode = _blitSourceFilter;
        RenderTexture.active = null;
        Graphics.Blit(sourceRT, _planTarget, _planMaterial);
        RenderTexture.active = null;
    }

    /// <summary>
    /// 单趟 5-Tap 重建，输出到 **2× 源图** 的中间纹理，再由 RawImage 点采样拉伸到屏幕。
    ///
    /// 为什么不能直接 Blit 到屏幕 RT：屏幕/源通常不是整数倍（实测 2304/1366 = 1.686），
    /// 此时相邻输出像素只差 0.59 texel，而四个邻点仅偏移 ±1/3 texel ——
    /// 五个采样点全部落在同一个源 texel 内，ko 全为 0、权重全为 0，
    /// 输出去掉 0.001 保底项后精确等于中心色，数学上退化成 nearest。
    /// 只有先光栅化到 2×（整数倍）中间图，邻点才会稳定跨 texel，算法才成立。
    ///
    /// 采样要求：源纹理 <c>Point</c>（否则 tex2D 先做双线性，5-tap 失去意义）、
    /// wrap <c>Clamp</c>（四个邻点会探出 1/3 texel，避免边缘被对边污染）。
    /// </summary>
    private void BlitFiveTap(RenderTexture sourceRT)
    {
        sourceRT.filterMode = FilterMode.Point;
        sourceRT.wrapMode = TextureWrapMode.Clamp;
        RenderTexture.active = null;
        // _planTarget 在 2× 模式下已被固化为 2× 中间图（见 EnsureRotRT）
        Graphics.Blit(sourceRT, _planTarget, _planFiveTapMaterial);
        RenderTexture.active = null;
    }

    /// <summary>
    /// 跑两趟 RotSprite ×2 片段着色器:
    ///   Pass0 (fixup)   —— 源纹理 → _fixRT（W×H），透明像素修复；
    ///   Pass1 (scale2x) —— _fixRT → _rotRT（2×），一级 Scale2x。
    /// 两段均经 Graphics.Blit 光栅化，无 compute、无 LUT。
    /// _SrcW/_SrcH 在 EnsureRotRT 建图时按尺寸写一次，不再每帧写。
    /// </summary>
    private void BlitRotSprite(RenderTexture sourceRT)
    {
        RenderTexture.active = null;
        Graphics.Blit(sourceRT, _planFix, _planRotMaterial, 0);
        Graphics.Blit(_planFix, _planTarget, _planRotMaterial, 1);
        RenderTexture.active = null;
    }

    /// <summary>
    /// Hook 雨世界本体更改分辨率:改写为使用本模组的目标分辨率,防止游戏本体把窗口调小。
    /// 模组未初始化时直接吞掉请求,保持 Unity 建窗时的状态不变。
    /// </summary>
    /// <param name="width">本体的目标宽度。</param>
    /// <param name="height">本体的目标高度。</param>
    /// <param name="fullscreen">是否全屏。</param>
    private static void HookScreenSetResolution(int width, int height, bool fullscreen)
    {
        if (!Instance._initialized)
        {
            // 启动阶段吞掉本体 / 其他模组对 Screen.SetResolution 的请求。
            // 实测 Awake 时窗口已经是正确的模组分辨率（如上次的 2304x1296），
            // 放行本体的 1366x768 反而会多出一段「本体分辨率」切换，且窗口重建时
            // 还会带出一次全屏。保持不动才对；引擎自己冒出来的全屏由 Update() 里的
            // 启动守护按住，最终尺寸由 ApplyResolution() 确认。
            return;
        }
        var res = Instance.TargetResolution;
        Instance.OnResolutionChanged(ref res, width, height);
        ScreenSetResolutionTrampoline(res.x, res.y, fullscreen);
    }
}