using System;
using Menu;
using Menu.Remix;
using Menu.Remix.MixedUI;
using UnityEngine;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    private const int TargetWidthMin = 1366;
    private const int TargetWidthMax = 7680;

    private const float SharpnessMin = 1f;
    private const float SharpnessMax = 100f;

    //布局锚点:本模组列宽 150,语言列左缘 x=891
    //排版不依赖固定间距:等在雨世界本体加载完设置页后,实测「保存文件」区所有控件的真实最左最右,
    //用真实宽度在屏幕列与语言列之间做等间隙排版(见 SpaceSaveFilesEvenly),ModColumnLeft 仅作测量失败的兜底
    private const float ModColumnLeft = 430f;
    private const float ModColumnWidth = 150f;
    private const float LanguageColumnLeft = 891f;

    private static readonly Slider.SliderID SharpnessSliderID = new("RT_Sharpness");

    /// <summary>获取本模组的配置对象(<see cref="ResolutionOptions"/>)。</summary>
    public ResolutionOptions Options => ModOptions;

    /// <summary>把异常转发到 BepInEx 日志。</summary>
    /// <param name="ex">要记录的异常。</param>
    public void LogError(System.Exception ex) => Logger.LogError(ex);

    /// <summary>保存本模组配置到磁盘(Remix 存档文件),失败时记录日志。</summary>
    public void SaveGameConfig()
    {
        try
        {
            ModOptions?.SaveConfig();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex);
        }
    }

    /// <summary>
    /// 在雨世界本体设置菜单(OptionsMenu)中,把本模组选项放到「屏幕」分辨率列与「保存文件」列的中间空隙区。
    /// 排版:顶部标题与「SCREEN」同列,开关与「全屏」按钮同一行,字段 Label 在上、控件在下一行,且 Label 居中。
    /// </summary>
    /// <param name="menu">雨世界设置菜单实例。</param>
    /// <param name="x0">本模组列应放置的左缘 x 坐标,由 <see cref="SpaceSaveFilesEvenly"/> 计算得出。</param>
    private void BuildGameMenuControls(OptionsMenu menu, float x0)
    {
        var opts = Options;
        if (opts == null || menu.fullScreenButton == null || menu.pages.Count == 0) return;

        var page = menu.pages[0];

        //顶部标题(与 SCREEN 标题同高度),标题/文案居中于本列中心线
        page.subObjects.Add(new MenuLabel(menu, page, menu.Translate("ResolutionTweak"), new Vector2(x0, 660f),
            new Vector2(150f, 30f), false, null));

        //「着色器缩放」做成与全屏按钮相同的按钮样式,点击切换;与「全屏」同一行
        page.subObjects.Add(new ShaderToggleButton(menu, page, new Vector2(x0, 620f), new Vector2(150f, 30f)));

        //各 Label 与控件同宽且同中心线(x0+75=505),彼此居中对齐;行与行之间留足间隙
        page.subObjects.Add(new MenuLabel(menu, page, menu.Translate("Target Width"), new Vector2(x0, 590f),
            new Vector2(150f, 20f), false, null));
        AddTargetWidthUpdown(menu, page, opts, new Vector2(x0 + 10f, 540f));

        page.subObjects.Add(new MenuLabel(menu, page, menu.Translate("Sharpness"), new Vector2(x0, 510f),
            new Vector2(150f, 20f), false, null));
        page.subObjects.Add(new RTSlider(menu, page, "", new Vector2(x0, 470f), new Vector2(130f, 30f),
            SharpnessSliderID,
            () => !(Instance?.Options.UseShaderScaling.Value ?? true)));
    }

    /// <summary>
    /// 目标宽度输入:直接内嵌 Remix 的 OpUpdown,通过 MenuTabWrapper/UIelementWrapper 包进原生设置页。
    /// 数值变化时立即保存配置并立刻应用分辨率(无防抖,便于实时看到窗口尺寸变化)。
    /// 注意 UIconfig 同一时刻只能绑定一个 UI 元素(cfgEntry.BoundUIconfig),若 Remix 菜单正占用则跳过本次生成。
    /// </summary>
    /// <param name="menu">雨世界设置菜单实例。</param>
    /// <param name="page">要添加控件的页面。</param>
    /// <param name="opts">本模组配置对象。</param>
    /// <param name="pos">输入框左上角位置。</param>
    private static void AddTargetWidthUpdown(OptionsMenu menu, Page page, ResolutionOptions opts, Vector2 pos)
    {
        if (opts.TargetWidth.BoundUIconfig != null) return;

        var tabWrapper = new MenuTabWrapper(menu, page);
        page.subObjects.Add(tabWrapper);

        var updown = new OpUpdown(opts.TargetWidth, new Vector2(pos.x, pos.y), 130f);
        updown.OnValueChanged += (upconfig, value, oldValue) =>
        {
            var plugin = ResolutionTweakPlugin.Instance;
            if (plugin?.Options == null) return;
            if (!int.TryParse(value, out var w)) return;
            w = Mathf.Clamp(w, TargetWidthMin, TargetWidthMax);
            plugin.Options.TargetWidth.Value = w;
            plugin.SaveGameConfig();
            plugin.ApplyResolution();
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
            if (s is MenuLabel ml && ml.text == menu.Translate("SAVE FILES"))
                Span(ml.pos.x, ml.pos.x + ml.size.x);
            else if (s is SimpleButton btn && btn.menuLabel?.text == menu.Translate("BACKUPS"))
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
            if (s is MenuLabel ml && ml.text == menu.Translate("SAVE FILES"))
            {
                ml.pos = new Vector2(ml.pos.x + dx, ml.pos.y);
            }
            else if (s is SimpleButton btn && btn.menuLabel?.text == menu.Translate("BACKUPS"))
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
    /// 清晰度滑块 ← 配置 的绑定(log15 曲线):滑块线性 0~1,配置值=15^t,即 1~15。
    /// 常见值 3~4 集中在滑块中部,&gt;10 已属极高。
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
            return Mathf.Clamp01(Mathf.Log(x) / Mathf.Log(15f));
        }

        return orig(self, slider);
    }

    /// <summary>
    /// 清晰度滑块 ← 用户拖动 的回写(原生 SliderSetValue 的 Hook 覆盖):
    /// 把 0~1 的滑块位置经 log15 反变换写回配置,并立即保存(拖动时每帧生效,无防抖)。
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
            float newValue = Mathf.Clamp(Mathf.Pow(15f, t), SharpnessMin, SharpnessMax);
            if (plugin.Options != null && Math.Abs(plugin.Options.Sharpness.Value - newValue) > 0.0001f)
            {
                plugin.Options.Sharpness.Value = newValue;
                plugin.SaveGameConfig();
            }
        }

        orig(self, slider, value);
    }

    /// <summary>清晰度滑块的控件类型,支持按委托动态置灰。</summary>
    private sealed class RTSlider : HorizontalSlider
    {
        private readonly Func<bool> _greyedOutWhen;

        /// <summary>创建一个可动态置灰的横向滑块。</summary>
        /// <param name="menu">所属菜单。</param>
        /// <param name="owner">所属菜单对象。</param>
        /// <param name="text">滑块文本。</param>
        /// <param name="pos">左上角位置。</param>
        /// <param name="size">尺寸。</param>
        /// <param name="id">滑块唯一 ID(用于识别本模组的清晰度滑块)。</param>
        /// <param name="greyedOutWhen">返回 true 时滑块置灰。</param>
        public RTSlider(global::Menu.Menu menu, MenuObject owner, string text, Vector2 pos, Vector2 size,
            Slider.SliderID id, Func<bool> greyedOutWhen)
            : base(menu, owner, text, pos, size, id, false)
        {
            _greyedOutWhen = greyedOutWhen;
        }

        /// <summary>每帧更新置灰状态。</summary>
        public override void Update()
        {
            base.Update();
            buttonBehav.greyedOut = _greyedOutWhen();
        }
    }

    /// <summary>「着色器缩放」开关,同全屏按钮风格:点击切换,文本显示当前状态。</summary>
    private sealed class ShaderToggleButton : SimpleButton
    {
        /// <summary>创建着色器缩放开关按钮。</summary>
        /// <param name="menu">所属菜单。</param>
        /// <param name="owner">所属菜单对象。</param>
        /// <param name="pos">左上角位置。</param>
        /// <param name="size">尺寸。</param>
        public ShaderToggleButton(global::Menu.Menu menu, MenuObject owner, Vector2 pos, Vector2 size)
            : base(menu, owner, "", "RT_SHADER", pos, size)
        {
        }

        /// <summary>每帧把按钮文本刷新为当前开关状态。</summary>
        public override void Update()
        {
            base.Update();
            var on = ResolutionTweakPlugin.Instance?.Options?.UseShaderScaling.Value ?? false;
            menuLabel.text = menu.Translate(on ? "SHADER ON" : "SHADER OFF");
        }

        /// <summary>点击时切换着色器缩放开关,保存并立即应用。</summary>
        public override void Clicked()
        {
            base.Clicked();
            var plugin = ResolutionTweakPlugin.Instance;
            if (plugin?.Options == null) return;
            plugin.Options.UseShaderScaling.Value = !plugin.Options.UseShaderScaling.Value;
            plugin.SaveGameConfig();
            plugin.ApplyResolution();
        }
    }
}