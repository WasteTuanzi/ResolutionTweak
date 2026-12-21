using System;
using System.Collections.Generic;
using Menu.Remix.MixedUI;
using UnityEngine;
namespace Tuanzi.ResolutionTweak;

public sealed class ResolutionOptions : OptionInterface
{
    public const string ModeNearest = "Nearest";
    public const string ModeSmooth = "Smooth";
    public const string ModeEdgePred = "EdgePred";
    public const string ModeFiveTap = "FiveTap";

    public readonly Configurable<int> TargetWidth;
    public readonly Configurable<string> ScalingMode;
    public readonly Configurable<float> Sharpness;
    public readonly Configurable<bool> ResizableWindow;

    private OpLabel _statusLabel = null!;
    private OpUpdown _sharpnessUpdown = null!;
    private OpUpdown _targetWidthUpdown = null!;
    private OpLabel _autoWidthLabel = null!;
    private OpLabel _targetHeightLabel = null!;
    private (int width, int height, string mode, float sharpness, int target, bool auto, bool resize) _shown;

    public bool IsSmoothMode =>
        string.Equals(ScalingMode.Value, ModeSmooth, StringComparison.OrdinalIgnoreCase);

    public bool IsEdgePredMode =>
        string.Equals(ScalingMode.Value, ModeEdgePred, StringComparison.OrdinalIgnoreCase);

    public bool IsFiveTapMode =>
        string.Equals(ScalingMode.Value, ModeFiveTap, StringComparison.OrdinalIgnoreCase);

    public bool SharpnessEnabled => IsSmoothMode;

    public ResolutionOptions()
    {
        TargetWidth = config.Bind<int>("TargetWidth", 1920, new ConfigAcceptableRange<int>(1366, 7680));
        ScalingMode = config.Bind<string>("ScalingMode", ModeSmooth);
        Sharpness = config.Bind<float>("Sharpness", 10f, new ConfigAcceptableRange<float>(1.0f, 100f));
        ResizableWindow = config.Bind<bool>("ResizableWindow", false);
    }

    public void SaveConfig()
    {
        try
        {
            MachineConnector.SaveConfig(this);
        }
        catch (Exception ex)
        {
            ResolutionTweakPlugin.Instance?.LogError(ex);
        }
    }

    public override void Initialize()
    {
        base.Initialize();
        var tab = new OpTab(this, Translate("Resolution Settings"));
        Tabs = [tab];
        const float y = 580f;
        const float x = 20f;
        tab.AddItems(
            new OpLabel(x, y, Translate("ResolutionTweak"), true),
            new OpLabel(x, y - 30f, Translate("Scaling Mode:")),
            new OpComboBox(ScalingMode, new Vector2(x + 140f, y - 34f), 180f, BuildModeItems())
            {
                listHeight = 3
            },
            new OpLabel(x, y - 125f, Translate("Sharpness:")),
            _sharpnessUpdown = new OpUpdown(Sharpness, new Vector2(x + 140f, y - 129f), 120f, 1),
            new OpLabel(x + 270f, y - 125f, Translate("1 = Smooth, higher = Sharper")),
            new OpRect(new Vector2(x, y - 145f), new Vector2(450f, 2f)),
            new OpLabel(x, y - 178f, Translate("Target Width:")),
            _targetWidthUpdown = new OpUpdown(TargetWidth, new Vector2(x + 140f, y - 182f), 100f),
            _autoWidthLabel = new OpLabel(x + 250f, y - 178f, ""),
            new OpLabel(x, y - 208f, Translate("Target Height:")),
            _targetHeightLabel = new OpLabel(x + 140f, y - 208f, ""),
            new OpLabel(x, y - 238f, Translate("Resizable Window:")),
            new OpCheckBox(ResizableWindow, new Vector2(x + 140f, y - 242f)),
            new OpRect(new Vector2(x, y - 268f), new Vector2(450f, 2f)),
            new OpLabel(x, y - 296f, Translate("Mode Description:"), true),
            new OpLabel(x + 20f, y - 319f, Translate("Nearest: Exact pixel centres, single pass")),
            new OpLabel(x + 20f, y - 339f, Translate("Smooth: Sub-pixel smooth filter, sharpness adjustable")),
            new OpLabel(x + 20f, y - 359f, Translate("EdgePred: Scale2x with colour tolerance")),
            new OpLabel(x + 20f, y - 379f, Translate("FiveTap: Single-pass 5-tap reconstruction, works at any scale")),
            new OpRect(new Vector2(x, y - 403f), new Vector2(450f, 2f)),
            _statusLabel = new OpLabel(x, y - 427f, "")
        );

        _shown = default;
        RefreshStatus();
    }

    private static List<ListItem> BuildModeItems()
    {
        return new List<ListItem>
        {
            new ListItem(ModeNearest, Translate("Nearest Neighbor"), 0)
            {
                desc = Translate("Nearest: Exact pixel centres, single pass")
            },
            new ListItem(ModeSmooth, Translate("Pixel Perfect Smooth"), 1)
            {
                desc = Translate("Smooth: Sub-pixel smooth filter, sharpness adjustable")
            },
            new ListItem(ModeEdgePred, Translate("Pixel Edge Prediction"), 2)
            {
                desc = Translate("EdgePred: Scale2x with colour tolerance")
            },
            new ListItem(ModeFiveTap, Translate("5-Tap (Hyllian)"), 3)
            {
                desc = Translate("FiveTap: Single-pass 5-tap reconstruction, works at any scale")
            }
        };
    }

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
    private static readonly string AutoText = Translate("auto");
    private static readonly string WidthAutoText = Translate("Width (auto)");

    public override void Update()
    {
        base.Update();

        RefreshStatus();
    }

    private void RefreshStatus()
    {
        var plugin = ResolutionTweakPlugin.Instance;
        bool auto = plugin.TargetWidthIsAuto;
        var state = (Screen.width, Screen.height, ScalingMode.Value, Sharpness.Value,
            TargetWidth.Value, auto, ResizableWindow.Value);
        if (state == _shown) return;
        _shown = state;

        _statusLabel.text = BuildStatusText();
        _sharpnessUpdown.greyedOut = !SharpnessEnabled;
        _targetWidthUpdown.greyedOut = auto;
        var target = plugin.TargetResolution;
        _autoWidthLabel.text = auto ? $"{WidthAutoText}: {target.x}px" : "";
        _targetHeightLabel.text = $"{target.y}px ({AutoText})";
    }
}
