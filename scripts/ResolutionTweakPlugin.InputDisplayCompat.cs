using System;
using System.Reflection;
using MonoMod.RuntimeDetour;
using Tuanzi.Utils;
using UnityEngine;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    // ============================================================
    // InputDisplay (slime-cubed.inputdisplay / RWInputDisplay.dll) 兼容补丁
    //
    // 问题:本模组把游戏窗口强制设为目标分辨率(如 1920x1080 或显示器原生分辨率),
    // 而雨世界本体的 Futile 逻辑坐标系仍是 ScreenSize.x × 768(如 1366x768),
    // 低分辨率渲染再被 shader 拉伸到窗口。这使「窗口像素」与「逻辑像素」不再 1:1。
    //
    // InputDisplay 在按 "[" 调整位置时直接把 Input.mousePosition(窗口像素)当作
    // Futile 逻辑坐标写入 Origin(Origin = Input.mousePosition)。窗口大于逻辑空间时,
    // Origin 会超出可见逻辑区域,导致整个按键图 UI 被摆到屏幕外 → 「UI 消失」。
    //
    // 修复:仅在检测到 InputDisplay 已加载时,运行时 Hook 其三个方法,
    // 把「窗口像素 → 逻辑像素」换算注入进来(换算系数 = pixelWidth/Screen.width,
    // 与 Futile.mousePosition 原生公式一致;无缩放时系数为 1,行为完全不变)。
    // Hook 与属性/字段访问统一复用 HookUtilsExtensions,避免反复反射取值。
    //
    // 本段只在该模块已加载时运行,其公开 API 是稳定契约,因此不做空判断、
    // 不包 TryCatch。仅 trampoline 的运行时生成存在真实风险,单独对它做回滚。
    // 属性/字段访问与原生 Move 调用都预编译成强类型委托,热路径里没有反射。
    // ============================================================

    private static Hook? _idMoveHook;
    private static Hook? _idButtonHoverHook;
    private static Hook? _idAnalogHoverHook;
    /// <summary>编译后的原生 Move 调用器（把 Action&lt;InputGraphic&gt; 包成 Action&lt;object&gt;）。</summary>
    private static Action<object>? _idMoveOrig;
    private static Func<object, Vector2> _idButtonRelPosGetter;
    private static Func<object, Vector2> _idAnalogRelPosGetter;
    private static Func<Vector2> _idOriginGetter;
    private static Action<Vector2> _idOriginSetter;
    private static Func<float> _idButtonSizeGetter;
    private static Func<float> _idAnalogRadiusGetter;

    /// <summary>
    /// 查找并 Hook InputDisplay 的坐标处理。InputDisplay 未安装时静默跳过。
    /// </summary>
    private void PatchInputDisplayCompatibility()
    {
        try
        {
            var asm = FindInputDisplayAssembly();
            if (asm == null)
            {
                Logger.LogInfo("✅ InputDisplay not installed, compatibility patch skipped");
                return;
            }

            var pluginType = asm.GetType("RWInputDisplay.RWInputDisplay")!;
            var graphicType = asm.GetType("RWInputDisplay.RWInputDisplay+InputGraphic")!;
            var buttonType = asm.GetType("RWInputDisplay.RWInputDisplay+InputButton")!;
            var analogType = asm.GetType("RWInputDisplay.RWInputDisplay+InputAnalog")!;

            // Origin 有公开 getter+setter,用 CreateStaticAccessor 生成强类型访问器
            var originProp = pluginType.GetProperty("Origin", BindingFlags.Public | BindingFlags.Static)!;
            originProp.CreateStaticAccessor(out _idOriginGetter, out _idOriginSetter);

            // relPos 用 CreateAccessor 生成强类型访问器(InputButton/InputAnalog 是运行时类型,
            // 须经 MakeGenericMethod 实例化),包成 Func<object, Vector2> 便于 Hook 回调直接取用
            var buildRelPosGetter = typeof(ResolutionTweakPlugin)
                .GetMethod(nameof(BuildRelPosGetter), BindingFlags.NonPublic | BindingFlags.Static)!;
            _idButtonRelPosGetter = (Func<object, Vector2>)buildRelPosGetter
                .MakeGenericMethod(buttonType)
                .Invoke(null, [buttonType.GetField("relPos", BindingFlags.Public | BindingFlags.Instance)!])!;
            _idAnalogRelPosGetter = (Func<object, Vector2>)buildRelPosGetter
                .MakeGenericMethod(analogType)
                .Invoke(null, [analogType.GetField("relPos", BindingFlags.Public | BindingFlags.Instance)!])!;

            // Size/Radius 是只读计算属性(无 setter), 用 CreateStaticGetter 只生成 getter
            var sizeProp = buttonType.GetProperty("Size", BindingFlags.Public | BindingFlags.Static)!;
            var radiusProp = analogType.GetProperty("Radius", BindingFlags.Public | BindingFlags.Static)!;
            _idButtonSizeGetter = sizeProp.CreateStaticGetter<float>();
            _idAnalogRadiusGetter = radiusProp.CreateStaticGetter<float>();

            var moveMethod = graphicType.GetMethod("Move", BindingFlags.Public | BindingFlags.Instance)!;
            var buttonHoverMethod = buttonType.GetMethod("get_IsMouseOver", BindingFlags.Public | BindingFlags.Instance)!;
            var analogHoverMethod = analogType.GetMethod("get_IsMouseOver", BindingFlags.Public | BindingFlags.Instance)!;

            var hook = new Action<object>(OnInputGraphicMove).HookTo(moveMethod);
            try
            {
                // 原生 Move 的 trampoline 需要精确的实例类型(InputGraphic),
                // 用运行时构造的 Action<T> 生成,避免 object 签名产生非法调用 IL
                var moveDelegateType = typeof(Action<>).MakeGenericType(graphicType);
                var trampoline = ((MethodInfo)hook.GenerateTrampoline(moveDelegateType.GetMethod("Invoke")))
                    .CreateDelegate(moveDelegateType);
                // 把运行时类型的 Action<InputGraphic> 包成 Action<object>，只做一次反射。
                // 旧实现每次 Move 都走 DynamicInvoke（反射 + object[] 分配），这是逐帧热路径。
                var wrap = typeof(ResolutionTweakPlugin)
                    .GetMethod(nameof(WrapMoveTrampoline), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(graphicType);
                _idMoveOrig = (Action<object>)wrap.Invoke(null, [trampoline])!;
                _idMoveHook = hook; // 只有拿到原生 Move 的 trampoline 才正式挂载, 否则回滚
            }
            catch (Exception ex)
            {
                Logger.LogError($"⚠️ Cannot create trampoline for InputDisplay.Move, skip: {ex.Message}");
                hook.Dispose();
            }

            _idButtonHoverHook = new Func<object, bool>(OnInputButtonIsMouseOver).HookTo(buttonHoverMethod);
            _idAnalogHoverHook = new Func<object, bool>(OnInputAnalogIsMouseOver).HookTo(analogHoverMethod);

            Logger.LogInfo($"✅ InputDisplay compatibility patches applied (Move:{_idMoveHook != null}, ButtonHover:{_idButtonHoverHook != null}, AnalogHover:{_idAnalogHoverHook != null})");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex);
        }
    }

    /// <summary>从已加载程序集中按简单名查找 InputDisplay。</summary>
    private static Assembly? FindInputDisplayAssembly()
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.GetName().Name == "RWInputDisplay") return asm;
        }
        try
        {
            return Assembly.Load("RWInputDisplay");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把强类型原生 Move trampoline 包成 <see cref="Action{T}"/>，之后零反射调用。</summary>
    private static Action<object> WrapMoveTrampoline<TGraphic>(Delegate trampoline)
    {
        var call = (Action<TGraphic>)trampoline;
        return self => call((TGraphic)self);
    }

    /// <summary>
    /// 用 CreateAccessor 为运行时类型(InputButton/InputAnalog)的 relPos 字段生成强类型访问器,
    /// 再包成 Func&lt;object, Vector2&gt; 供 Hook 回调使用 —— 相比 FieldInfo.GetValue 免去装箱与反射。
    /// 泛型实参由 Patch 时 MakeGenericMethod 传入。
    /// </summary>
    private static Func<object, Vector2> BuildRelPosGetter<TInstance>(FieldInfo field)
    {
        field.CreateAccessor<TInstance, Vector2>(out var getter, out _);
        return instance => getter((TInstance)instance);
    }

    /// <summary>把窗口像素坐标换算为 Futile 逻辑像素坐标(无缩放时为恒等变换)。</summary>
    private static Vector2 WindowToLogical(Vector2 p)
    {
        var screen = Futile.screen;
        return new Vector2(
            p.x * screen.pixelWidth / (float)Screen.width,
            p.y * screen.pixelHeight / (float)Screen.height);
    }

    /// <summary>
    /// Hook InputGraphic.Move:放置前把 Origin 从窗口像素换算到逻辑像素。
    /// 拖动偏移等内部运算仍全部使用窗口像素,保持自洽,因此拖动/按键调整都精确跟随鼠标。
    /// </summary>
    private static void OnInputGraphicMove(object self)
    {
        var orig = _idMoveOrig;
        if (orig == null) return;

        var origin = _idOriginGetter!();
        var logical = WindowToLogical(origin);
        if (logical == origin)
        {
            orig(self);
            return;
        }

        // 临时把 Origin 换成逻辑坐标执行原生 Move,完事后还原(保留窗口像素配置值)
        _idOriginSetter(logical);
        orig(self);
        _idOriginSetter(origin);
    }

    /// <summary>Hook InputButton.IsMouseOver:命中判定改为逻辑坐标,与视觉渲染位置一致。</summary>
    private static bool OnInputButtonIsMouseOver(object self)
    {
        var mouse = (Vector2)Futile.mousePosition;
        var origin = WindowToLogical(_idOriginGetter!());
        var relPos = _idButtonRelPosGetter(self);
        float size = _idButtonSizeGetter!();
        float x = mouse.x - origin.x - relPos.x;
        float y = mouse.y - origin.y - relPos.y;
        return x >= 0f && y >= 0f && x <= size && y <= size;
    }

    /// <summary>Hook InputAnalog.IsMouseOver:命中判定改为逻辑坐标,与视觉渲染位置一致。</summary>
    private static bool OnInputAnalogIsMouseOver(object self)
    {
        var mouse = (Vector2)Futile.mousePosition;
        var origin = WindowToLogical(_idOriginGetter!());
        var relPos = _idAnalogRelPosGetter(self);
        float radius = _idAnalogRadiusGetter();
        float x = mouse.x - origin.x - relPos.x - radius;
        float y = mouse.y - origin.y - relPos.y - radius;
        return x * x + y * y <= radius * radius;
    }
}