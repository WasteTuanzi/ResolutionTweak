using System;
using System.Collections.Generic;
using Menu;
using Menu.Remix;
using Menu.Remix.MixedUI;
using UnityEngine;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    /// <summary>游戏内选项页里的「目标宽度」输入框,全屏时由 Update Hook 置灰。</summary>
    private static OpUpdown? _gameMenuTargetWidthUpdown;
    private static MenuLabel? _gameMenuTargetWidthLabel;
    private static bool? _lastWidthAutoState;
    private static OpCheckBox? _gameMenuResizable;
    private static SelectOneButton? _activeResolution;
    private static string _originalResolutionText = "";
    private static int _shownWidth, _shownHeight;

    private static void RefreshResolutionText(OptionsMenu menu)
    {
        var buttons = menu.screenResolutionButtons;
        if (buttons == null) return;
        if (_activeResolution == null || !_activeResolution.AmISelected)
        {
            if (_activeResolution != null) _activeResolution.menuLabel.text = _originalResolutionText;
            _activeResolution = Array.Find(buttons, button => button.AmISelected);
            if (_activeResolution == null) return;
            _originalResolutionText = _activeResolution.menuLabel.text;
            _shownWidth = _shownHeight = 0;
        }

        // A display request can finish after the menu has been reconstructed.
        // Report what Unity actually presents, including any display cap.
        int w = Instance._screenW, h = Instance._screenH;
        if (w <= 0 || h <= 0 || (_shownWidth == w && _shownHeight == h)) return;
        _shownWidth = w;
        _shownHeight = h;
        string ratio = global::Options.aspectRatioStrings[_activeResolution.buttonArrayIndex];
        _activeResolution.menuLabel.text = $"{w} x {h}  [{ratio}]";
    }

    private const int TargetWidthMin = 1366;
    private const int TargetWidthMax = 7680;

    private const float SharpnessMin = 1f;
    private const float SharpnessMax = 100f;

    //布局锚点:本模组列宽 266,语言列左缘 x=891
    //排版不依赖固定间距:等在雨世界本体加载完设置页后,实测「保存文件」区所有控件的真实最左最右,
    //用真实宽度在屏幕列与语言列之间做等间隙排版(见 SpaceSaveFilesEvenly),ModColumnLeft 仅作测量失败的兜底
    private const float ModColumnLeft = 360f;
    private const float ModColumnWidth = 266f;
    private const float LanguageColumnLeft = 891f;

    private static readonly Slider.SliderID SharpnessSliderID = new("RT_Sharpness");

    private static MenuLabel LeftLabel(OptionsMenu menu, Page page, string text, Vector2 pos)
    {
        // MenuLabel.GrafUpdate adds half the box width even for a left anchor.
        var label = new MenuLabel(menu, page, text, pos, new Vector2(0f, 20f), false, null);
        label.label.alignment = FLabelAlignment.Left;
        label.label.anchorX = 0f;
        return label;
    }

    /// <summary>获取本模组的配置对象(<see cref="ResolutionOptions"/>)。</summary>
    public ResolutionOptions Options => ModOptions;

    /// <summary>把异常转发到 BepInEx 日志。</summary>
    /// <param name="ex">要记录的异常。</param>
    public void LogError(System.Exception ex) => Logger.LogError(ex);

    private float _saveSharpnessAt;

    public void SaveGameConfig()
    {
        _saveSharpnessAt = 0;
        ModOptions.SaveConfig();
    }

    /// <summary>
    /// 在雨世界本体设置菜单(OptionsMenu)中,把本模组选项放到「屏幕」分辨率列与「保存文件」列的中间空隙区。
    /// 排版沿用原始紧凑布局:label 在左、控件在右、同一行;四行 label 同 x/size、控件同 x。
    /// </summary>
    /// <param name="menu">雨世界设置菜单实例。</param>
    /// <param name="x0">本模组列应放置的左缘 x 坐标,由 <see cref="SpaceSaveFilesEvenly"/> 计算得出。</param>
    private void BuildGameMenuControls(OptionsMenu menu, float x0)
    {
        var opts = Options;
        if (opts == null || menu.fullScreenButton == null || menu.pages.Count == 0) return;

        var page = menu.pages[0];

        float controlX = x0 + 132f;
        page.subObjects.Add(new MenuLabel(menu, page, menu.Translate("ResolutionTweak"), new Vector2(x0, 660f),
            new Vector2(ModColumnWidth, 30f), false, null));

        // The combo expands 3 × 20 + 10 pixels downwards. Leave room for its
        // entire hit area above the width field even while the list is open.
        page.subObjects.Add(LeftLabel(menu, page, menu.Translate("Scaling Mode"), new Vector2(x0, 625f)));
        var sharpness = new HorizontalSlider(menu, page, "", new Vector2(controlX, 485f),
            new Vector2(80f, 30f), SharpnessSliderID, false);
        sharpness.buttonBehav.greyedOut = !opts.SharpnessEnabled;
        AddScalingModeCombo(menu, page, opts, new Vector2(controlX, 623f), ModColumnWidth - 132f, sharpness);

        _gameMenuTargetWidthLabel = LeftLabel(menu, page, menu.Translate("Target Width"), new Vector2(x0, 520f));
        page.subObjects.Add(_gameMenuTargetWidthLabel);
        AddTargetWidthUpdown(menu, page, opts, new Vector2(controlX, 515f));

        page.subObjects.Add(LeftLabel(menu, page, menu.Translate("Sharpness"), new Vector2(x0, 490f)));
        page.subObjects.Add(sharpness);

        page.subObjects.Add(LeftLabel(menu, page, menu.Translate("Resizable Window"), new Vector2(x0, 460f)));
        AddResizableCheckBox(menu, page, opts, new Vector2(controlX, 458f));
    }

    /// <summary>
    /// 缩放模式下拉:直接内嵌 Remix 的 OpComboBox,通过 MenuTabWrapper/UIelementWrapper 包进原生设置页。
    /// 配置里存稳定 ID(Nearest/Smooth/EdgePred/FiveTap),界面显示翻译后的名称;选中后立即保存并切换滤镜。
    /// 注意 UIconfig 同一时刻只能绑定一个 UI 元素(cfgEntry.BoundUIconfig),若 Remix 菜单正占用则跳过本次生成。
    /// </summary>
    /// <param name="menu">雨世界设置菜单实例。</param>
    /// <param name="page">要添加控件的页面。</param>
    /// <param name="opts">本模组配置对象。</param>
    /// <param name="pos">下拉框左下角位置(UIelement 锚点为左下,元素体 = [pos.y, pos.y+24])。</param>
    /// <param name="width">下拉框宽度。</param>
    private static void AddScalingModeCombo(OptionsMenu menu, Page page, ResolutionOptions opts,
        Vector2 pos, float width, HorizontalSlider sharpness)
    {
        if (opts.ScalingMode.BoundUIconfig != null) return;

        var tabWrapper = new MenuTabWrapper(menu, page);
        page.subObjects.Add(tabWrapper);

        var combo = new OpComboBox(opts.ScalingMode, pos, width, BuildModeItems(menu.Translate));
        combo.listHeight = 3;
        // 包进 MenuTabWrapper 后 ConfigContainer 不会代写配置,这里显式回写
        combo.OnValueUpdate += (cfg, value, oldValue) =>
        {
            var plugin = ResolutionTweakPlugin.Instance;
            if (plugin?.Options == null) return;
            if (value != ResolutionOptions.ModeNearest &&
                value != ResolutionOptions.ModeSmooth &&
                value != ResolutionOptions.ModeEdgePred &&
                value != ResolutionOptions.ModeFiveTap) return;
            if (plugin.Options.ScalingMode.Value == value) return;
            plugin.Options.ScalingMode.Value = value;
            sharpness.buttonBehav.greyedOut = !opts.SharpnessEnabled;
            plugin.SaveGameConfig();
        };
        _ = new UIelementWrapper(tabWrapper, combo);
    }

    private static void AddResizableCheckBox(OptionsMenu menu, Page page, ResolutionOptions opts, Vector2 pos)
    {
        if (opts.ResizableWindow.BoundUIconfig != null) return;
        var tabWrapper = new MenuTabWrapper(menu, page);
        page.subObjects.Add(tabWrapper);
        var check = _gameMenuResizable = new OpCheckBox(opts.ResizableWindow, pos);
        check.OnValueUpdate += (_, value, _) =>
        {
            if (!bool.TryParse(value, out bool enabled) || opts.ResizableWindow.Value == enabled) return;
            opts.ResizableWindow.Value = enabled;
            opts.SaveConfig();
        };
        _ = new UIelementWrapper(tabWrapper, check);
    }

    /// <summary>
    /// Hook <see cref="OptionsMenu.Update"/>：全屏时把「目标宽度」输入框置灰。
    /// 全屏分辨率由模组自动取显示器最大同比例模式，玩家无需也不能手设；
    /// 在设置页里切换全屏/窗口后会立刻跟着变，不用重进菜单。
    /// </summary>
    private static void OnOptionsMenuUpdate(On.Menu.OptionsMenu.orig_Update orig, OptionsMenu self)
    {
        orig(self);
        RefreshResolutionText(self);
        bool auto = Instance?.TargetWidthIsAuto ?? false;
        if (_lastWidthAutoState == auto || _gameMenuTargetWidthLabel == null) return;
        _lastWidthAutoState = auto;
        if (_gameMenuResizable != null)
            _gameMenuResizable.greyedOut = self.manager.rainWorld.options.fullScreen;
        if (_gameMenuTargetWidthUpdown != null)
            _gameMenuTargetWidthUpdown.greyedOut = auto;

        _gameMenuTargetWidthLabel.text = self.Translate(auto ? "Width (auto)" : "Target Width");
    }

    /// <summary>构造缩放模式下拉的候选项(配置存稳定 ID,界面显示翻译名)。</summary>
    private static List<ListItem> BuildModeItems(Func<string, string> translate)
    {
        return new List<ListItem>
        {
            new ListItem(ResolutionOptions.ModeNearest, translate("Nearest Neighbor"), 0),
            new ListItem(ResolutionOptions.ModeSmooth, translate("Pixel Perfect Smooth"), 1),
            new ListItem(ResolutionOptions.ModeEdgePred, translate("Pixel Edge Prediction"), 2),
            new ListItem(ResolutionOptions.ModeFiveTap, translate("5-Tap (Hyllian)"), 3)
        };
    }

    /// <summary>
    /// 目标宽度输入:直接内嵌 Remix 的 OpUpdown,通过 MenuTabWrapper/UIelementWrapper 包进原生设置页。
    /// 数值变化时立即保存配置并立刻应用分辨率(无防抖,便于实时看到窗口尺寸变化)。
    /// 注意 UIconfig 同一时刻只能绑定一个 UI 元素(cfgEntry.BoundUIconfig),若 Remix 菜单正占用则跳过本次生成。
    /// </summary>
    /// <param name="menu">雨世界设置菜单实例。</param>
    /// <param name="page">要添加控件的页面。</param>
    /// <param name="opts">本模组配置对象。</param>
    /// <param name="pos">输入框左下角位置(UIelement 锚点为左下,元素体 = [pos.y, pos.y+30])。</param>
    private static void AddTargetWidthUpdown(OptionsMenu menu, Page page, ResolutionOptions opts, Vector2 pos)
    {
        if (opts.TargetWidth.BoundUIconfig != null) return;

        var tabWrapper = new MenuTabWrapper(menu, page);
        page.subObjects.Add(tabWrapper);

        var updown = new OpUpdown(opts.TargetWidth, new Vector2(pos.x, pos.y), 80f);
        _gameMenuTargetWidthUpdown = updown;
        updown.OnValueChanged += (upconfig, value, oldValue) =>
        {
            var plugin = ResolutionTweakPlugin.Instance;
            if (plugin?.Options == null || plugin.TargetWidthIsAuto) return;
            if (!int.TryParse(value, out var w)) return;
            w = Mathf.Clamp(w, TargetWidthMin, TargetWidthMax);
            if (w == plugin.Options.TargetWidth.Value) return;
            plugin.Options.TargetWidth.Value = w;
            plugin.SaveGameConfig();
        };
        _ = new UIelementWrapper(tabWrapper, updown);
    }

    /// <summary>
    /// 在雨世界本体加载完设置页后调用,做「按实测尺寸排版」:
    /// 1. 先测量「保存文件」区所有控件(档位/标题/备份/RESET圆圈/警告文字)的实际最左最右边界——
    ///    按钮宽度随语言变化(如法语更宽)会被如实计入;
    /// 2. 用真实宽度在「屏幕列右缘」与「语言按钮列左缘」之间做等间隙排版(屏幕/本模组/保存三栏+语言列),
    ///    即 间隙 = (语言左缘-屏幕右缘-本模组宽-保存区宽)/3;
    /// 3. 按计算出的偏移量平移保存文件区,并返回本模组列应放的 x0。
    /// 这样任何语言的保存区右缘都不会越进语言列,同时三栏间距保持一致。
    /// </summary>
    /// <param name="menu">雨世界设置菜单实例。</param>
    /// <returns>本模组列应放置的左缘 x 坐标,供 <see cref="BuildGameMenuControls"/> 使用;测量失败时退回 <see cref="ModColumnLeft"/>。</returns>
    private static float SpaceSaveFilesEvenly(OptionsMenu menu)
    {
        if (menu.saveSlotButtons == null || menu.saveSlotButtons.Length == 0 || menu.pages.Count == 0)
            return ModColumnLeft;

        var page = menu.pages[0];

        //——1. 测量保存文件区所有控件的实际左右边界——
        string saveTitle = menu.Translate("SAVE FILES"), backups = menu.Translate("BACKUPS");
        float minX = float.MaxValue, maxX = float.MinValue;
        void Span(float left, float right)
        {
            if (left < minX) minX = left;
            if (right > maxX) maxX = right;
        }

        foreach (var slot in menu.saveSlotButtons)
            Span(slot.pos.x, slot.pos.x + slot.size.x);

        foreach (var s in page.subObjects)
        {
            if (s is MenuLabel ml && ml.text == saveTitle)
                Span(ml.pos.x, ml.pos.x + ml.size.x);
            else if (s is SimpleButton btn && btn.menuLabel?.text == backups)
                Span(btn.pos.x, btn.pos.x + btn.size.x);
        }
        if (menu.wipeSaveButton != null)
        {
            float rad = menu.wipeSaveButton.rad + 15f; // 含按下放大余量
            Span(menu.wipeSaveButton.pos.x - rad, menu.wipeSaveButton.pos.x + rad);
        }
        if (menu.resetWarningText != null)
            Span(menu.resetWarningText.pos.x, menu.resetWarningText.pos.x + menu.resetWarningText.size.x);

        if (minX > maxX) return ModColumnLeft; // 什么都测不到,退回默认位置

        float saveW = maxX - minX;

        //——2. 运行时实测相邻列边界——
        float screenRight = (menu.fullScreenButton != null)
            ? menu.fullScreenButton.pos.x + menu.fullScreenButton.size.x
            : 350f;
        float langLeft = (menu.languageButtons != null && menu.languageButtons.Length > 0)
            ? menu.languageButtons[0].pos.x
            : LanguageColumnLeft + 55f;

        //——3. 三栏之间等间隙:屏幕列固定,本模组列与保存列按保存区真实宽度排——
        float gap = (langLeft - screenRight - ModColumnWidth - saveW) / 3f;
        if (gap < 0f) gap = 0f; // 保存区太宽放不下时至少紧贴,不越进语言列

        float modX0 = screenRight + gap;
        float saveLeft = modX0 + ModColumnWidth + gap;

        //——4. 平移保存文件区,使左缘落在 saveLeft——
        float dx = saveLeft - minX;
        if (Mathf.Abs(dx) < 0.01f) dx = 0f;

        foreach (var slot in menu.saveSlotButtons)
            slot.pos = new Vector2(slot.pos.x + dx, slot.pos.y);
        foreach (var s in page.subObjects)
        {
            if (s is MenuLabel ml && ml.text == saveTitle)
            {
                ml.pos = new Vector2(ml.pos.x + dx, ml.pos.y);
            }
            else if (s is SimpleButton btn && btn.menuLabel?.text == backups)
            {
                btn.pos = new Vector2(btn.pos.x + dx, btn.pos.y);
            }
        }
        if (menu.wipeSaveButton != null)
            menu.wipeSaveButton.pos = new Vector2(menu.wipeSaveButton.pos.x + dx, menu.wipeSaveButton.pos.y);
        if (menu.resetWarningText != null)
            menu.resetWarningText.pos = new Vector2(menu.resetWarningText.pos.x + dx, menu.resetWarningText.pos.y);

        return modX0;
    }

    /// <summary>清晰度滑块被选中时,页面底部提示显示当前清晰度数值(原生提示的 Hook 覆盖)。</summary>
    /// <param name="orig">原生 UpdateInfoText 委托。</param>
    /// <param name="self">雨世界设置菜单实例。</param>
    /// <returns>页面底部要显示的提示文本。</returns>
    private static string OptionsMenuUpdateInfoText(On.Menu.OptionsMenu.orig_UpdateInfoText orig, OptionsMenu self)
    {
        if (self.selectedObject is Slider s && s.ID == SharpnessSliderID)
        {
            var plugin = ResolutionTweakPlugin.Instance;
            float v = plugin?.Options?.Sharpness.Value ?? 0f;
            return self.Translate("Sharpness") + $": {v:f1}";
        }

        return orig(self);
    }

    /// <summary>
    /// 清晰度滑块 ← 配置 的绑定(log100 曲线):滑块线性 0~1,配置值=100^t,即 1~100。
    /// </summary>
    /// <param name="orig">原生 ValueOfSlider 委托。</param>
    /// <param name="self">雨世界设置菜单实例。</param>
    /// <param name="slider">当前处理的滑块。</param>
    /// <returns>滑块在 0~1 范围内的归一化位置。</returns>
    private static float OptionsMenuValueOfSlider(On.Menu.OptionsMenu.orig_ValueOfSlider orig, OptionsMenu self,
        Slider slider)
    {
        if (slider.ID == SharpnessSliderID)
        {
            var val = Instance?.Options?.Sharpness.Value;
            if (!val.HasValue) return 0f;
            float x = Mathf.Clamp(val.Value, SharpnessMin, SharpnessMax);
            return Mathf.Clamp01(Mathf.Log(x) / Mathf.Log(SharpnessMax));
        }

        return orig(self, slider);
    }

    /// <summary>
    /// 清晰度滑块 ← 用户拖动 的回写(原生 SliderSetValue 的 Hook 覆盖):
    /// 把 0~1 的滑块位置经 log100 反变换写回配置,即刻预览并延迟合并写盘。
    /// </summary>
    /// <param name="orig">原生 SliderSetValue 委托。</param>
    /// <param name="self">雨世界设置菜单实例。</param>
    /// <param name="slider">当前处理的滑块。</param>
    /// <param name="value">滑块目标位置(0~1)。</param>
    private static void OptionsMenu_SliderSetValue(On.Menu.OptionsMenu.orig_SliderSetValue orig, OptionsMenu self,
        Slider slider, float value)
    {
        var plugin = ResolutionTweakPlugin.Instance;
        if (slider.ID == SharpnessSliderID && plugin)
        {
            float t = Mathf.Clamp01(value);
            float newValue = Mathf.Clamp(Mathf.Pow(SharpnessMax, t), SharpnessMin, SharpnessMax);
            if (plugin.Options != null && Math.Abs(plugin.Options.Sharpness.Value - newValue) > 0.0001f)
            {
                plugin.Options.Sharpness.Value = newValue;
                plugin._saveSharpnessAt = Time.unscaledTime + 0.3f;
            }
        }

        orig(self, slider, value);
    }
}
