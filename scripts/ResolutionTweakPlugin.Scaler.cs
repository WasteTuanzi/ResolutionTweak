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
    private RenderTexture? _lastSourceRT;

    // Scaler 属性
    private bool UseShaderScaling => ModOptions.UseShaderScaling.Value;
    private float TexelsPerPixel => ModOptions.Sharpness.Value;

    // 静态反射和Hook字段
    private static readonly Action<Vector3> MousePositionSetter;
    private static readonly Func<Futile, RawImage> CameraImageGetter;
    private static readonly int SourceResolution = Shader.PropertyToID("_SourceResolution");
    private static readonly int PerPixel = Shader.PropertyToID("_TexelsPerPixel");
    private static readonly Action<int, int, bool> ScreenSetResolutionTrampoline;
    private static readonly NativeDetour ScreenSetResolutionDetour;

    /// <summary>
    /// 统一的静态构造函数:用反射初始化 Futile 私有字段访问器,并 Hook Screen.SetResolution。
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

            var bundle = AssetBundle.LoadFromFile(bundlePath);
            if (!bundle)
            {
                Logger.LogWarning($"Failed to load bundle: {bundlePath}");
                return;
            }

            _shader = bundle.LoadAsset<Shader>("assets/shaders/pixelperfectsmooth.shader");
            bundle.Unload(false);

            if (!_shader || !_shader.isSupported)
            {
                Logger.LogWarning("Shader not supported");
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
        if (_finalRT)
        {
            _finalRT.Release();
            _finalRT = null;
        }
        
        if (_material)
        {
            Destroy(_material);
            _material = null;
        }
        _shader = null;
    }

    /// <summary>分辨率变化时更新逆缩放系数与最终渲染纹理尺寸。</summary>
    /// <param name="resolution">目标分辨率(引用传入,用于更新渲染目标尺寸)。</param>
    /// <param name="srcW">源(当前)屏幕宽度。</param>
    /// <param name="srcH">源(当前)屏幕高度。</param>
    public void OnResolutionChanged(ref IntVector2 resolution, int srcW, int srcH)
    {
        if (!_initialized || !_material) return;
        
        int screenW = resolution.x;
        int screenH = resolution.y;
        _invScreenW = 1f / screenW;
        _invScreenH = 1f / screenH;
        
        if (_finalRT && (screenW != _lastRTW || screenH != _lastRTH))
        {
            _finalRT.Release();
            _finalRT = null;
        }
        
        if (!_finalRT)
        {
            _finalRT = new RenderTexture(screenW, screenH, 0)
            {
                filterMode = FilterMode.Bilinear
            };
            //立即接管UI引用,避免旧RT释放后RawImage还指着它闪现黑帧
            if (_cameraImage) _cameraImage.texture = _finalRT;
        }
        _lastRTW = screenW;
        _lastRTH = screenH;
        _cachedUvRect = new Rect(0f, 0f, 1f, 1f);
    }

    /// <summary>每帧执行:若开启着色器缩放,把雨世界渲染纹理经自定义 shader 缩放到最终纹理并显示。</summary>
    [MethodImpl((MethodImplOptions)512)] // 激进优化
    private void Update()
    {
        if (!_initialized || !_material || !_cameraImage) return;
        
        Cursor.visible = !Screen.fullScreen;
        var sourceRT = Futile.screen!.renderTexture;
        if (!sourceRT || !_finalRT) return;

        //屏幕RT被本体重建时(分辨率切换)先跳帧,避免用旧引用Blit出黑一帧
        if (sourceRT != _lastSourceRT)
        {
            _lastSourceRT = sourceRT;
            return;
        }

        sourceRT.filterMode = FilterMode.Bilinear;
        _material.SetVector(SourceResolution, new Vector4(sourceRT.width, sourceRT.height));
        _material.SetFloat(PerPixel, UseShaderScaling ? TexelsPerPixel : 0f);
        RenderTexture.active = null;
        Graphics.Blit(sourceRT, _finalRT, _material);
        RenderTexture.active = null;
        _cameraImage.texture = _finalRT;
        _cameraImage.uvRect = _cachedUvRect;
        
        //修正鼠标位置
        var rawMouse = Input.mousePosition;
        var screen = Futile.screen;
        MousePositionSetter(new Vector3(
            Mathf.Clamp01(rawMouse.x * _invScreenW) * screen.pixelWidth,
            Mathf.Clamp01(rawMouse.y * _invScreenH) * screen.pixelHeight
        ));
    }

    /// <summary>
    /// Hook 雨世界本体更改分辨率:改写为使用本模组的目标分辨率,防止游戏本体把窗口调小。
    /// 模组未初始化时忽略,让本体行为保持原样。
    /// </summary>
    /// <param name="width">本体的目标宽度。</param>
    /// <param name="height">本体的目标高度。</param>
    /// <param name="fullscreen">是否全屏。</param>
    private static void HookScreenSetResolution(int width, int height, bool fullscreen)
    {
        //模组未初始化时忽略，防止游戏本体将窗口调小
        if (!Instance._initialized) return;
        var res = Instance.TargetResolution;
        Instance.OnResolutionChanged(ref res, width, height);
        ScreenSetResolutionTrampoline(res.x, res.y, fullscreen);
    }
}