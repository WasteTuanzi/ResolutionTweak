using Menu.Remix.MixedUI;
using UnityEngine;
namespace Tuanzi.ResolutionTweak;

/// <summary>本模组的 Remix 配置接口:定义可配置项并构建 Remix 配置页。</summary>
public sealed class ResolutionOptions : OptionInterface
{
    /// <summary>窗口化模式下的目标宽度(像素)。</summary>
    public readonly Configurable<int> TargetWidth;

    /// <summary>是否启用 GPU 着色器缩放。</summary>
    public readonly Configurable<bool> UseShaderScaling;

    /// <summary>清晰度参数(1=柔化,越大越锐利)。</summary>
    public readonly Configurable<float> Sharpness;

    private OpLabel _statusLabel = null!;

    /// <summary>绑定各配置项,并在 Remix 配置变更时自动应用分辨率。</summary>
    public ResolutionOptions()
    {
        TargetWidth = config.Bind<int>("TargetWidth", 1920, new ConfigAcceptableRange<int>(1366, 7680));
        UseShaderScaling = config.Bind<bool>("UseShaderScaling", true);
        Sharpness = config.Bind<float>("Sharpness", 10f, new ConfigAcceptableRange<float>(1.0f, 100f));
        base.OnConfigChanged += ApplyOptions;
    }

    /// <summary>Remix 配置变更回调:立即应用分辨率。</summary>
    private static void ApplyOptions()
    {
        ResolutionTweakPlugin.Instance?.ApplyResolution();
    }

    /// <summary>把配置保存到 Remix 存档文件,失败时记录日志。</summary>
    public void SaveConfig()
    {
        try
        {
            MachineConnector.SaveConfig(this);
        }
        catch (System.Exception ex)
        {
            ResolutionTweakPlugin.Instance?.LogError(ex);
        }
    }
    
    
    /// <summary>构建 Remix 配置页:列出着色器缩放、清晰度、目标宽度等选项与说明。</summary>
    public override void Initialize()
    {
        base.Initialize();
        var tab = new OpTab(this, Translate("Resolution Settings"));
        Tabs = [tab];
        const float y = 580f;
        const float x = 20f;
        tab.AddItems(
            new OpLabel(x, y, Translate("ResolutionTweak"), true),
            new OpCheckBox(UseShaderScaling, new Vector2(x, y - 45f)),
            new OpLabel(x + 30f, y - 40f, Translate("Enable Shader Scaling")),
            new OpLabel(x + 250f, y - 40f, Translate("Off = Original Display")),
            new OpLabel(x, y - 95f, Translate("Sharpness:")),
            new OpUpdown(Sharpness, new Vector2(x + 140f, y - 99f), 120f, 1),
            new OpLabel(x + 270f, y - 90f, Translate("1 = Smooth, higher = Sharper")),
            new OpRect(new Vector2(x, y - 145f), new Vector2(450f, 2f)),
            new OpLabel(x, y - 195f, Translate("Target Width:")),
            new OpUpdown(TargetWidth, new Vector2(x + 120f, y - 199f), 100f),
            new OpLabel(x, y - 245f, Translate("Target Height:")), 
            new OpRect(new Vector2(x, y - 290f), new Vector2(450f, 2f)),
            new OpLabel(x, y - 340f, Translate("Mode Description:"), true),
            new OpLabel(x + 20f, y - 368f, Translate("Off: Use original game display")),
            new OpLabel(x + 20f, y - 390f, Translate("On: GPU shader scaling + anti-aliasing")),
            new OpLabel(x + 20f, y - 412f, Translate("Sharpness: 1=Smooth, higher=Sharper")),
            new OpRect(new Vector2(x, y - 460f), new Vector2(450f, 2f)),
            _statusLabel = new OpLabel(x, y - 530f, "")
        );

        _statusLabel.text =
            $"{Translate("Current:")} {Screen.width}x{Screen.height} | {Translate("Mode:")} {(UseShaderScaling.Value
                ? $"{Translate("Shader")} ({Translate("Sharpness")}: {Sharpness.Value:F1})"
                : Translate("Original Display"))}";
    }

    private static readonly string CurrentText = Translate("Current:");
    private static readonly string ModeText = Translate("Mode:");
    private static readonly string ShaderText = Translate("Shader");
    private static readonly string SharpnessText = Translate("Sharpness:");
    private static readonly string OriginalDisplayText = Translate("Original Display");
    private static readonly string TargetHeightText = Translate("Target Height:");
    private static readonly string AutoText = Translate("auto");

    /// <summary>每帧刷新状态栏文本与「目标高度」显示。</summary>
    public override void Update()
    {
        base.Update();

        _statusLabel.text =
            $"{CurrentText} {Screen.width}x{Screen.height} | {ModeText} {(UseShaderScaling.Value
                ? $"{ShaderText} ({SharpnessText} {Sharpness.Value:F1})"
                : OriginalDisplayText)}";

        // 更新目标高度显示
        var targetRes = ResolutionTweakPlugin.Instance?.TargetResolution;
        if (!targetRes.HasValue) return;
        var tab = Tabs[0];
        if (tab?.items == null) return;
        foreach (var item in tab.items)
        {
            if (item is not OpLabel label || label.text?.StartsWith(TargetHeightText) != true) continue;
            label.text = $"{TargetHeightText}{targetRes.Value.y}px ({AutoText})";
            break;
        }
    }
}