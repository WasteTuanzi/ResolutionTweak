using System;
using System.IO;
using System.Reflection;
using MonoMod.RuntimeDetour;
using MonoMod.Cil;
using UnityEngine;
using UnityEngine.UI;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    private string? _filterKeyword;
    private Material? _presentMaterial;
    private RawImage? _cameraImage;
    private PresentGeometry _geometry;
    private RenderTexture? _lastSourceRT;
    private static readonly int SharpnessId = Shader.PropertyToID("_Sharpness");
    private static readonly int ContentRectId = Shader.PropertyToID("_ContentRect");
    private static readonly int SourceResolutionId = Shader.PropertyToID("_SourceResolution");

    private ILHook? _mouseMapping;
    private Material? _originalMaterial;
    private Rect _originalUv;

    // Futile lazily caches mousePosition until LateUpdate. Transform its raw
    // input at that point so every consumer sees the same value, in any order.
    private void InitMouseMapping()
    {
        var getter = typeof(Futile).GetProperty(nameof(Futile.mousePosition))!.GetMethod!;
        _mouseMapping = new ILHook(getter, il =>
        {
            var cursor = new ILCursor(il);
            if (cursor.TryGotoNext(MoveType.After, i => i.MatchCall<Input>("get_mousePosition")))
                cursor.EmitDelegate<Func<Vector3, Vector3>>(MapMouse);
            else
                Logger.LogWarning("Futile mouse read changed, using vanilla input");
        });
    }

    // Use the same snapshot as the last presented frame. Futile handles
    // ordinary scaling itself and caches the result until LateUpdate.
    private Vector3 MapMouse(Vector3 raw) => _geometry.HasLetterbox ? _geometry.MapMouse(raw) : raw;

    private static string GetPlatformFile() => Application.platform switch
    {
        RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor => "windows",
        RuntimePlatform.LinuxPlayer or RuntimePlatform.LinuxEditor => "linux",
        _ => throw new PlatformNotSupportedException()
    };

    private void InitializePresenter()
    {
        if (_presentMaterial) return;
        var futile = Futile.instance;
        if (!futile) return;
        _cameraImage = typeof(Futile).GetField("_cameraImage", BindingFlags.NonPublic | BindingFlags.Instance)?
            .GetValue(futile) as RawImage;
        if (_cameraImage == null)
        {
            Logger.LogWarning("Futile camera image unavailable, keeping vanilla presentation");
            return;
        }
        _originalMaterial = _cameraImage.material;
        _originalUv = _cameraImage.uvRect;
        LoadPresentShader();
    }

    private void LoadPresentShader()
    {
        try
        {
            var dllFolder = Path.GetDirectoryName(GetType().Assembly.Location);
            if (string.IsNullOrEmpty(dllFolder)) throw new DirectoryNotFoundException("Dll directory not found");
            var modFolder = Path.GetDirectoryName(dllFolder);
            if (string.IsNullOrEmpty(modFolder)) throw new DirectoryNotFoundException("Mod folder not found");
            var bundlePath = Path.Combine(modFolder, "shaders", GetPlatformFile());
            if (!File.Exists(bundlePath))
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

            Shader shader;
            try { shader = bundle.LoadAsset<Shader>("assets/shaders/resolutiontweakpresent.shader"); }
            finally { bundle.Unload(false); }
            if (!shader || !shader.isSupported)
            {
                Logger.LogWarning($"No usable present shader [device={SystemInfo.graphicsDeviceType}]");
                return;
            }

            _presentMaterial = new Material(shader);
            InitMouseMapping();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex);
        }
    }

    private void UpdateFilter()
    {
        if (_presentMaterial is null) return;
        string? next = ModOptions.IsSmoothMode ? "RT_SMOOTH" :
            ModOptions.IsEdgePredMode ? "RT_EDGE" : ModOptions.IsFiveTapMode ? "RT_FIVE" : null;
        if (_filterKeyword == next) return;
        if (_filterKeyword != null) _presentMaterial.DisableKeyword(_filterKeyword);
        if (next != null) _presentMaterial.EnableKeyword(next);
        _filterKeyword = next;
    }

    private void UpdateSharpness() =>
        _presentMaterial?.SetFloat(SharpnessId, ModOptions.Sharpness.Value);

    private void RefreshPresentation(RenderTexture? source, int width, int height)
    {
        if (_presentMaterial is null || _cameraImage is null || source is null || !source) return;
        if (!ReferenceEquals(source, _lastSourceRT))
        {
            _cameraImage.texture = source;
            _cameraImage.uvRect = new Rect(0f, 0f, 1f, 1f);
            _cameraImage.material = _presentMaterial;
            _lastSourceRT = source;
            _presentMaterial.SetVector(SourceResolutionId, new Vector2(source.width, source.height));
        }
        _geometry = new PresentGeometry(source.width, source.height, width, height);
        _presentMaterial.SetVector(ContentRectId, _geometry.NormalizedRect);
    }

    private void CleanupPresenter()
    {
        if (_cameraImage is not null && _cameraImage && _cameraImage.material == _presentMaterial && Futile.screen != null)
        {
            _cameraImage.texture = Futile.screen.renderTexture;
            _cameraImage.material = _originalMaterial;
            _cameraImage.uvRect = _originalUv;
        }
        if (_presentMaterial) Destroy(_presentMaterial);
        _presentMaterial = null;
        _filterKeyword = null;
        _cameraImage = null;
        _lastSourceRT = null;
        _geometry = default;
    }
}
