using System;
using System.Reflection;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    // ============================================================
    // Helping Hand (HelpingHand.dll) 兼容补丁
    //
    // 问题:HelpingHand 在 Awake 时给 On.RainWorld.Update 挂了一个「每帧」钩子,
    // 只要 Screen.width/height != options.ScreenSize 就执行:
    //     Screen.SetResolution(options.ScreenSize.x, options.ScreenSize.y, false);
    //     Screen.fullScreen = options.fullScreen;
    //     Futile.instance.UpdateScreenWidth(options.ScreenSize.x);
    // 而本模组的核心恰恰是让窗口分辨率 != options.ScreenSize(逻辑分辨率),两者叠加成
    // 每帧死循环:HelpingHand 把分辨率拉回 ScreenSize → 本模组 Screen.SetResolution 的
    // Detour 又改回目标分辨率 → 下一帧条件依旧成立 → 无限重复。每帧都在请求切换显示
    // 模式并销毁重建 RenderTexture,会拖死显卡驱动/主线程,表现为「启动黑屏、开场音还在、
    // 系统无响应、只能硬重启」。
    //
    // 修复:仅在检测到 HelpingHand 时,把它挂在 On.RainWorld.Update 上的那个钩子摘掉。
    // HookGen 的事件带 remove 访问器(底层 HookEndpointManager.Remove),等价于 `-=`,
    // 摘除后其余钩子链与本体的 Update 逻辑完全不受影响。
    //
    // 定位方式:该钩子是本模组程序集中唯一签名为 (orig_Update, RainWorld) 的方法;
    // HelpingHand 用 Roslyn 的 <>c 缓存模式,委托实例存在 <>c 的静态字段里。
    // 找不到任何一项时只记日志跳过,绝不影响正常启动。
    // ============================================================

    /// <summary>
    /// 检测 HelpingHand,摘除其每帧强制分辨率的 RainWorld.Update 钩子(与本模组冲突会死锁)。
    /// HelpingHand 未安装或未找到该钩子时静默/降级跳过。
    /// </summary>
    private static bool _helpingHandPatched;

    private void PatchHelpingHandCompatibility()
    {
        // Awake 与 OnModsInit 都会调用（谁先谁后取决于 BepInEx 加载顺序），只摘一次。
        if (_helpingHandPatched) return;
        try
        {
            var asm = FindHelpingHandAssembly();
            if (asm == null)
            {
                Logger.LogInfo("✅ HelpingHand not installed, compatibility patch skipped");
                return;
            }

            var hookMethod = FindHelpingHandUpdateHook(asm);
            if (hookMethod == null)
            {
                Logger.LogWarning("⚠️ HelpingHand detected but its RainWorld.Update resolution hook was not found, patch skipped");
                return;
            }

            if (FindSubscribedDelegate(hookMethod.DeclaringType!, hookMethod) is not On.RainWorld.hook_Update hookDelegate)
            {
                Logger.LogWarning("⚠️ HelpingHand detected but its cached Update delegate was not found, patch skipped");
                return;
            }

            // 从 HookGen 事件上摘除,等价于 HelpingHand 从未挂过这个钩子
            On.RainWorld.Update -= hookDelegate;
            _helpingHandPatched = true;
            Logger.LogInfo("✅ HelpingHand compatibility patch applied (per-frame resolution enforcement disabled)");
        }
        catch (Exception ex)
        {
            Logger.LogError($"❌ HelpingHand compatibility patch failed: {ex.Message}");
        }
    }

    /// <summary>从已加载程序集中按简单名查找 HelpingHand;名字不符时退回按类型全名查找。</summary>
    private static Assembly? FindHelpingHandAssembly()
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.GetName().Name?.Equals("HelpingHand", StringComparison.OrdinalIgnoreCase) == true)
                return asm;
        }
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.GetType("HelpingHand.Plugin", false) != null)
                return asm;
        }
        try
        {
            return Assembly.Load("HelpingHand");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 找出 HelpingHand 里签名为 <c>(orig_Update, RainWorld)</c> 的 RainWorld.Update 钩子方法。
    /// 该签名在其程序集中唯一,可稳定定位,不依赖编译器生成的 <c>b__</c> 名称。
    /// </summary>
    private static MethodInfo? FindHelpingHandUpdateHook(Assembly asm)
    {
        var origUpdateType = typeof(On.RainWorld.orig_Update);
        foreach (var type in SafeGetTypes(asm))
        {
            if (type == null) continue;
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                              BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType == origUpdateType && ps[1].ParameterType == typeof(RainWorld))
                    return m;
            }
        }
        return null;
    }

    /// <summary>在声明类型(<c>&lt;&gt;c</c>)的静态字段里取出缓存该方法的委托实例。</summary>
    private static Delegate? FindSubscribedDelegate(Type declaringType, MethodInfo method)
    {
        foreach (var field in declaringType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
        {
            if (!typeof(Delegate).IsAssignableFrom(field.FieldType)) continue;
            if (field.GetValue(null) is not Delegate d) continue;
            if (IsSameMethod(d.Method, method)) return d;
        }
        return null;
    }

    /// <summary>比较两个 MethodInfo 是否指向同一方法(避免反射实例差异导致 == 失效)。</summary>
    private static bool IsSameMethod(MethodInfo a, MethodInfo b) =>
        a == b || (a.DeclaringType == b.DeclaringType && a.MetadataToken == b.MetadataToken);

    /// <summary>安全获取程序集全部类型:个别类型加载失败时返回已成功加载的部分。</summary>
    private static Type?[] SafeGetTypes(Assembly asm)
    {
        try
        {
            return asm.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types;
        }
    }
}
