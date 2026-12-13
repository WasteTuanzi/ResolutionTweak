using System;
using System.Collections.Generic;
using Menu.Remix.MixedUI;
using UnityEngine;
namespace Tuanzi.ResolutionTweak;

/// <summary>本模组的 Remix 配置接口:定义可配置项并构建 Remix 配置页。</summary>
public sealed class ResolutionOptions : OptionInterface
{
    /// <summary>
    /// 缩放模式:最近邻。不使用缩放着色器,由 shader 以 <c>_TexelsPerPixel = 0</c>
    /// 做精确像素中心采样(等价于点采样),画面保留原始像素颗粒、无任何混合。
    /// </summary>
    public const string ModeNearest = "Nearest";

    /// <summary>缩放模式:像素完美平滑(清晰度可调,在最近邻与双线性之间连续插值)。</summary>
    public const string ModeSmooth = "Smooth";

    /// <summary>
    /// 缩放模式:像素边缘预测。只做一级 RotSprite（fixup + Scale2x）得到 2× 图，
    /// 再由 Point 采样提交给游戏渲染,清晰度参数无效。
    /// 性能占用高于像素完美平滑,且可能导致 UI 文字轻微抖动,仅推荐像素风爱好者使用。
    /// </summary>
    public const string ModeEdgePred = "EdgePred";

    /// <summary>
    /// 缩放模式:5-Tap（Hyllian 十字五点重建，Wuppo 的 shaderMasterShaderHD 同款）。
    /// 单趟重建到 2× 中间图（与 RotSprite 共用 2× 管线），按中心与四邻的色差算权重；
    /// 廉价且不会像 RotSprite 那样改变 UI 文字形状。必须整数倍（2×）光栅化，
    /// 直接放大到非整数倍屏幕时五个采样点落在同一 texel，会退化成最近邻。
    /// </summary>
    public const string ModeFiveTap = "FiveTap";

    /// <summary>窗口化模式下的目标宽度(像素)。</summary>
    public readonly Configurable<int> TargetWidth;

    /// <summary>
    /// 启用的缩放模式,取值为 <see cref="ModeNearest"/> / <see cref="ModeSmooth"/> /
    /// <see cref="ModeEdgePred"/>。
    /// </summary>
    public readonly Configurable<string> ScalingMode;

    /// <summary>清晰度参数(1=柔化,越大越锐利)。仅在 <see cref="ModeSmooth"/> 下生效。</summary>
    public readonly Configurable<float> Sharpness;

    private OpLabel _statusLabel = null!;
    private OpUpdown _sharpnessUpdown = null!;
    private OpUpdown _targetWidthUpdown = null!;
    private OpLabel _autoWidthLabel = null!;
    private OpLabel _targetHeightLabel = null!;
    // 缓存上一次写入 UI 的值：OpLabel.text 的 setter 会重建字体纹理，只在变化时写。
    private string _lastStatusText = "";
    private string _lastAutoText = "";
    private int _lastTargetHeight = -1;

    /// <summary>当前是否选中最近邻模式。</summary>
    public bool IsNearestMode =>
        string.Equals(ScalingMode.Value, ModeNearest, StringComparison.OrdinalIgnoreCase);

    /// <summary>当前是否选中像素完美平滑模式。</summary>
    public bool IsSmoothMode =>
        string.Equals(ScalingMode.Value, ModeSmooth, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 当前是否选中像素边缘预测模式。
    /// <para>
    /// 该模式只做一级 Scale2x 产出 2× 图，再由 <c>FilterMode.Point</c> 提交，
    /// 最终由游戏侧拉伸到屏幕。若屏幕不是源尺寸的约 2×，最近邻重采样会丢弃
    /// 像素、出现颗粒大小不均——适合 2K/4K 屏或源分辨率接近屏幕一半的场景。
    /// </para>
    /// </summary>
    public bool IsEdgePredMode =>
        string.Equals(ScalingMode.Value, ModeEdgePred, StringComparison.OrdinalIgnoreCase);

    /// <summary>当前是否选中 5-Tap 模式。</summary>
    public bool IsFiveTapMode =>
        string.Equals(ScalingMode.Value, ModeFiveTap, StringComparison.OrdinalIgnoreCase);

    /// <summary>清晰度参数当前是否有效(仅像素完美平滑模式使用)。</summary>
    public bool SharpnessEnabled => IsSmoothMode;

    /// <summary>绑定各配置项,并在 Remix 配置变更时自动应用分辨率。</summary>
    public ResolutionOptions()
    {
        TargetWidth = config.Bind<int>("TargetWidth", 1920, new ConfigAcceptableRange<int>(1366, 7680));
        ScalingMode = config.Bind<string>("ScalingMode", ModeSmooth);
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
    
    
    /// <summary>构建 Remix 配置页:缩放模式、清晰度、目标宽度等选项与说明。</summary>
    public override void Initialize()
    {
        base.Initialize();
        var tab = new OpTab(this, Translate("Resolution Settings"));
        Tabs = [tab];
        const float y = 580f;
        const float x = 20f;
        tab.AddItems(
            new OpLabel(x, y, Translate("ResolutionTweak"), true),
            // 缩放模式下拉(Label 在左、控件在右的同行排版)。
            // 注意:OpComboBox 展开时列表向下延伸 70px(3 项 × 20px + 10)，
            // 其下第一行控件必须留在列表底端(y-39-70=y-109)之下并留余量，
            // 否则会被遮住(本体设置页曾经因此冲突)。
            new OpLabel(x, y - 35f, Translate("Scaling Mode:")),
            // listHeight 限制展开后最多显示 4 行：调色板模式还会继续增加，
            // 超过 4 项时 OpComboBox 自己画滚动条并支持鼠标滚轮，列表不会盖住下面的控件。
            new OpComboBox(ScalingMode, new Vector2(x + 140f, y - 39f), 180f, BuildModeItems())
            {
                listHeight = 4
            },
            new OpLabel(x, y - 145f, Translate("Sharpness:")),
            _sharpnessUpdown = new OpUpdown(Sharpness, new Vector2(x + 140f, y - 149f), 120f, 1),
            new OpLabel(x + 270f, y - 155f, Translate("1 = Smooth, higher = Sharper")),
            new OpRect(new Vector2(x, y - 175f), new Vector2(450f, 2f)),
            new OpLabel(x, y - 200f, Translate("Target Width:")),
            _targetWidthUpdown = new OpUpdown(TargetWidth, new Vector2(x + 140f, y - 204f), 100f),
            _autoWidthLabel = new OpLabel(x + 250f, y - 200f, ""),
            _targetHeightLabel = new OpLabel(x, y - 230f, Translate("Target Height:")), 
            new OpRect(new Vector2(x, y - 255f), new Vector2(450f, 2f)),
            new OpLabel(x, y - 285f, Translate("Mode Description:"), true),
            new OpLabel(x + 20f, y - 308f, Translate("Nearest: No shader, point sampling")),
            new OpLabel(x + 20f, y - 328f, Translate("Smooth: Nearest/bilinear hybrid, sharpness adjustable")),
            new OpLabel(x + 20f, y - 348f, Translate("EdgePred: RotSprite 2x only, point sampled by the game")),
            new OpLabel(x + 20f, y - 368f, Translate("FiveTap: Hyllian 5-tap, cheap, needs integer scale")),
            new OpRect(new Vector2(x, y - 392f), new Vector2(450f, 2f)),
            _statusLabel = new OpLabel(x, y - 418f, "")
        );

        _statusLabel.text = BuildStatusText();
    }

    /// <summary>构造缩放模式下拉框的候选项(配置存稳定 ID,界面显示翻译后的名称)。</summary>
    private static List<ListItem> BuildModeItems()
    {
        return new List<ListItem>
        {
            new ListItem(ModeNearest, Translate("Nearest Neighbor"), 0)
            {
                desc = Translate("Nearest: No shader, point sampling")
            },
            new ListItem(ModeSmooth, Translate("Pixel Perfect Smooth"), 1)
            {
                desc = Translate("Smooth: Nearest/bilinear hybrid, sharpness adjustable")
            },
            new ListItem(ModeEdgePred, Translate("Pixel Edge Prediction"), 2)
            {
                desc = Translate("EdgePred: RotSprite 2x only, point sampled by the game")
            },
            new ListItem(ModeFiveTap, Translate("5-Tap (Hyllian)"), 3)
            {
                desc = Translate("FiveTap: Hyllian 5-tap, cheap, needs integer scale")
            }
        };
    }

    /// <summary>拼装配置页底部状态栏文本。</summary>
    private string BuildStatusText()
    {
        string mode = IsEdgePredMode
            ? EdgePredModeText
            : IsFiveTapMode
                ? FiveTapModeText
                : IsSmoothMode
                    ? $"{SmoothModeText} ({SharpnessText} {Sharpness.Value:F1})"
                    : NearestModeText;

        return $"{CurrentText} {Screen.width}x{Screen.height} | {ModeText} {mode}";
    }

    private static readonly string CurrentText = Translate("Current:");
    private static readonly string ModeText = Translate("Mode:");
    private static readonly string SharpnessText = Translate("Sharpness:");
    private static readonly string NearestModeText = Translate("Nearest Neighbor");
    private static readonly string SmoothModeText = Translate("Pixel Perfect Smooth");
    private static readonly string EdgePredModeText = Translate("Pixel Edge Prediction");
    private static readonly string FiveTapModeText = Translate("5-Tap (Hyllian)");
    private static readonly string TargetHeightText = Translate("Target Height:");
    private static readonly string AutoText = Translate("auto");
    private static readonly string FullscreenAutoText = Translate("Fullscreen Auto");
    private static readonly string CappedByDisplayText = Translate("Capped by Display Height");

    /// <summary>每帧刷新状态栏与控件状态；只在值真的变化时才写 UI。</summary>
    public override void Update()
    {
        base.Update();

        string status = BuildStatusText();
        if (status != _lastStatusText)
        {
            _lastStatusText = status;
            _statusLabel.text = status;
        }

        // 最近邻与像素边缘预测模式不使用清晰度,输入框置灰
        _sharpnessUpdown.greyedOut = !SharpnessEnabled;

        var plugin = ResolutionTweakPlugin.Instance;
        // 每帧只算一次目标分辨率,下面「自动宽度」和「目标高度」复用。
        var targetRes = plugin?.TargetResolution;

        // 全屏时目标宽度由模组自动取显示器最大同比例模式,输入框置灰并标出自动值;
        // 窗口模式仍由玩家手动设置。不写回配置,切回窗口时保留原来的手动值。
        bool autoWidth = plugin?.TargetWidthIsAuto ?? false;
        _targetWidthUpdown.greyedOut = autoWidth;
        string autoText = autoWidth && targetRes.HasValue
            ? $"{FullscreenAutoText}: {targetRes.Value.x}px"
            : "";
        if (autoText != _lastAutoText)
        {
            _lastAutoText = autoText;
            _autoWidthLabel.text = autoText;
        }

        // 目标高度:直接持有标签引用,旧实现每帧遍历 tab.items 并按前缀找标签。
        if (!targetRes.HasValue) return;
        int height = targetRes.Value.y;
        if (height == _lastTargetHeight) return;
        _lastTargetHeight = height;
        _targetHeightLabel.text = $"{TargetHeightText}{height}px ({AutoText}, {CappedByDisplayText})";
    }
}
