using UnityEngine;
using UnityEngine.UI;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using RWCustom;
using Tuanzi.Utils;

namespace Tuanzi.ResolutionTweak;

public class UvRectScaler : MonoBehaviour
{
    public bool UseShaderScaling { get; set; } = true;
    public float TexelsPerPixel { get; set; } = 3f;

    private ManualLogSource Logger { get; set; } = null!;

    private static readonly Action<Vector3> MousePositionSetter;
    private static readonly Func<Futile, RawImage> CameraImageGetter;
    private static readonly int SourceResolution = Shader.PropertyToID("_SourceResolution");
    private static readonly int PerPixel = Shader.PropertyToID("_TexelsPerPixel");

    private Shader? _shader;
    private Material? _material;
    private bool _shaderLoaded;

    private RawImage _cameraImage = null!;
    private RenderTexture? _finalRT;
    private bool _initialized;


    private Rect _cachedUvRect = new(0, 0, 1, 1);


    // 缓存屏幕尺寸的倒数
    private float _invScreenW = 1f;
    private float _invScreenH = 1f;


    static UvRectScaler()
    {
        typeof(Futile).GetField("_mousePosition", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateStaticAccessor(out _, out MousePositionSetter);
        typeof(Futile).GetField("_cameraImage", BindingFlags.NonPublic | BindingFlags.Instance)!
            .CreateAccessor(out CameraImageGetter, out _);
    }

    public UvRectScaler WithLogger(ManualLogSource logger)
    {
        Logger = logger;
        return this;
    }

    public UvRectScaler WithOption(ResolutionOptions options)
    {
        UseShaderScaling = options.UseShaderScaling.Value;
        TexelsPerPixel = options.Sharpness.Value;
        if (!_shaderLoaded) LoadShader();
        return this;
    }
    private void Start()
    {
        if (_initialized) return;

        var futile = Futile.instance;
        if (!futile) return;

        _cameraImage = CameraImageGetter(futile);
        if (!_cameraImage) return;

        _initialized = true;

        LoadShader();
    }

    private void LoadShader()
    {
        try
        {
            var dllFolder = System.IO.Path.GetDirectoryName(GetType().Assembly.Location);
            if (string.IsNullOrEmpty(dllFolder)) throw new DirectoryNotFoundException("Dll directory not found");

            var modFolder = System.IO.Path.GetDirectoryName(dllFolder);
            if (string.IsNullOrEmpty(modFolder)) throw new DirectoryNotFoundException("Mod folder not found");

            // 根据操作系统选择平台文件
            var platformFile = GetPlatformFile();
            var bundlePath = System.IO.Path.Combine(modFolder, "shaders", platformFile);
            if (!System.IO.File.Exists(bundlePath))
            {
                Logger.LogWarning($"[UvRectScaler] Shader bundle not found: {bundlePath}");
                return;
            }

            var bundle = AssetBundle.LoadFromFile(bundlePath);
            if (!bundle)
            {
                Logger.LogWarning($"[UvRectScaler] Failed to load bundle: {bundlePath}");
                return;
            }

            _shader = bundle.LoadAsset<Shader>("assets/shaders/pixelperfectsmooth.shader");
            bundle.Unload(false);

            if (!_shader || !_shader.isSupported)
            {
                Logger.LogWarning("[UvRectScaler] Shader not supported");
                return;
            }

            _material = new Material(_shader);
            _shaderLoaded = true;
            Logger.LogInfo($"[UvRectScaler] ✅ Shader loaded from: {bundlePath}");
        }
        catch (PlatformNotSupportedException)
        {
            Logger.LogWarning("[UvRectScaler] Shader not supported in this platform.");
        }
        catch (System.Exception ex)
        {
            Logger.LogError($"[UvRectScaler] ❌ LoadShader error: {ex.Message}");
        }
    }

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
                Logger.LogWarning($"[UvRectScaler] Unsupported platform: {Application.platform}");
                throw new PlatformNotSupportedException();
        }
    }

    private void OnDisable()
    {
        if (!_cameraImage) return;
        _finalRT?.Release();
    }

    public void OnResolutionChanged(ref IntVector2 resolution, int srcW, int srcH)
    {
        int screenW = resolution.x;
        int screenH = resolution.y;
        _invScreenW = 1f / screenW;
        _invScreenH = 1f / screenH;
        _finalRT?.Release();
        _finalRT = new RenderTexture(screenW, screenH, 0)
        {
            filterMode = FilterMode.Bilinear
        };
        // 计算 UV 矩形
        _cachedUvRect = new Rect(0f, 0f, 1f, 1f);
    }
    
    [MethodImpl((MethodImplOptions)512)]
    private void Update()
    {
        if (!_shaderLoaded) return;
        Cursor.visible = !Screen.fullScreen;
        var sourceRT = Futile.screen!.renderTexture;

        // 每帧渲染 - 直接使用缓存的 _cachedUvRect
        sourceRT.filterMode = FilterMode.Bilinear;
        _material!.SetVector(SourceResolution, new Vector4(sourceRT.width, sourceRT.height));
        _material.SetFloat(PerPixel, UseShaderScaling ? TexelsPerPixel : 0f);
        Graphics.Blit(sourceRT, _finalRT, _material);
        _cameraImage.texture = _finalRT;
        _cameraImage.uvRect = _cachedUvRect;
        if (MousePositionSetter is null) return;
        var rawMouse = Input.mousePosition;
        var screen = Futile.screen;
        MousePositionSetter(new Vector3(
            Mathf.Clamp01(rawMouse.x * _invScreenW ) * screen.pixelWidth,
            Mathf.Clamp01(rawMouse.y * _invScreenH ) * screen.pixelHeight
        ));
    }

    private void OnDestroy()
    {
        _finalRT?.Release();
        if (!_material) return;
        Destroy(_material);
    }


}