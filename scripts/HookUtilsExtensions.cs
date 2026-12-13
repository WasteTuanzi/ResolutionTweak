using System;
using System.Linq.Expressions;
using System.Reflection;
using MonoMod.RuntimeDetour;

namespace Tuanzi.Utils;

/// <summary>
/// NativeDetour 和 Hook 的扩展方法工具类
/// 提供 Hook 创建、字段访问器生成和结构体内存操作功能
/// </summary>
public static class HookUtilsExtensions
{
    // ============================================================
    // Hook 相关 (支持实例方法)
    // ============================================================

    /// <summary>
    /// 使用 Hook 将当前方法 Hook 到目标方法（支持实例方法）
    /// </summary>
    /// <typeparam name="TDelegate">委托类型，必须与 Hook 方法签名匹配</typeparam>
    /// <param name="toMethod">Hook 方法（将替换目标方法执行的新方法）</param>
    /// <param name="fromMethod">被 Hook 的目标方法（将被替换的原始方法）</param>
    /// <param name="trampoline">
    /// 生成的 trampoline 委托，用于在 Hook 方法中调用原始方法。
    /// 在 Hook 方法中通过 trampoline.Invoke(...) 调用原方法实现链式调用。
    /// </param>
    /// <returns>Hook 实例，用于管理 Hook 的生命周期（可通过 Dispose 取消 Hook）</returns>
    /// <remarks>
    /// Hook 支持实例方法和静态方法，适用于大多数场景。
    /// 与 NativeDetour 不同，Hook 在托管代码层面工作，更安全且支持更多特性。
    /// </remarks>
    /// <example>
    /// <code>
    /// // Hook Player.Update 实例方法
    /// var updateMethod = typeof(Player).GetMethod("Update", [typeof(bool)]);
    /// _hookUpdate = new Action&lt;Player, bool&gt;(HookUpdate).HookTo(updateMethod, out _trampolineUpdate);
    /// // 在 Hook 方法中调用 _trampolineUpdate(self, eu) 执行原逻辑
    /// </code>
    /// </example>
    public static Hook HookTo<TDelegate>(
        this TDelegate toMethod,
        MethodInfo fromMethod,
        out TDelegate trampoline) where TDelegate : Delegate
    {
        var hook = new Hook(fromMethod, toMethod);
        trampoline = hook.GenerateTrampoline<TDelegate>();
        return hook;
    }

    /// <summary>
    /// 使用 Hook 将当前方法 Hook 到目标方法（支持实例方法，不生成 trampoline）
    /// </summary>
    /// <typeparam name="TDelegate">委托类型，必须与 Hook 方法签名匹配</typeparam>
    /// <param name="toMethod">Hook 方法（将替换目标方法执行的新方法）</param>
    /// <param name="fromMethod">被 Hook 的目标方法（将被替换的原始方法）</param>
    /// <returns>Hook 实例，用于管理 Hook 的生命周期</returns>
    /// <remarks>
    /// 此重载不生成 trampoline，适用于不需要调用原始方法的场景。
    /// 如果需要调用原始方法，请使用带 out trampoline 参数的重载。
    /// </remarks>
    public static Hook HookTo<TDelegate>(
        this TDelegate toMethod,
        MethodInfo fromMethod) where TDelegate : Delegate
    {
        return new Hook(fromMethod, toMethod);
    }

    // ============================================================
    // NativeDetour 相关 (仅支持静态方法)
    // ============================================================

    /// <summary>
    /// 使用 NativeDetour 将当前方法 Hook 到目标方法（仅支持静态方法）
    /// </summary>
    /// <typeparam name="TDelegate">委托类型，必须与 Hook 方法签名匹配</typeparam>
    /// <param name="toMethod">Hook 方法（将替换目标方法执行的新方法）</param>
    /// <param name="fromMethod">被 Hook 的目标方法（将被替换的原始方法）</param>
    /// <param name="trampoline">
    /// 生成的 trampoline 委托，用于在 Hook 方法中调用原始方法。
    /// 在 Hook 方法中通过 trampoline.Invoke(...) 调用原方法实现链式调用。
    /// </param>
    /// <returns>NativeDetour 实例，用于管理 Hook 的生命周期（可通过 Dispose 取消 Hook）</returns>
    /// <remarks>
    /// NativeDetour 在本地代码层面工作，性能更高但仅支持静态方法。
    /// 对于实例方法，请使用 HookTo。
    /// </remarks>
    /// <example>
    /// <code>
    /// // Hook Screen.SetResolution 静态方法
    /// var method = new Action&lt;int, int, bool&gt;(Screen.SetResolution).Method;
    /// _detour = new Action&lt;int, int, bool&gt;(HookSetResolution).HookToStatic(method, out _trampoline);
    /// // 在 Hook 方法中调用 _trampoline(width, height, fullscreen) 执行原逻辑
    /// </code>
    /// </example>
    public static NativeDetour HookToStatic<TDelegate>(
        this TDelegate toMethod,
        MethodInfo fromMethod,
        out TDelegate trampoline) where TDelegate : Delegate
    {
        var detour = new NativeDetour(fromMethod, toMethod.Method);
        trampoline = detour.GenerateTrampoline<TDelegate>();
        return detour;
    }

    /// <summary>
    /// 使用 NativeDetour 将当前方法 Hook 到目标方法（仅支持静态方法，不生成 trampoline）
    /// </summary>
    /// <typeparam name="TDelegate">委托类型，必须与 Hook 方法签名匹配</typeparam>
    /// <param name="toMethod">Hook 方法（将替换目标方法执行的新方法）</param>
    /// <param name="fromMethod">被 Hook 的目标方法（将被替换的原始方法）</param>
    /// <returns>NativeDetour 实例，用于管理 Hook 的生命周期</returns>
    /// <remarks>
    /// 此重载不生成 trampoline，适用于不需要调用原始方法的场景。
    /// 如果需要调用原始方法，请使用带 out trampoline 参数的重载。
    /// </remarks>
    public static NativeDetour HookToStatic<TDelegate>(
        this TDelegate toMethod,
        MethodInfo fromMethod) where TDelegate : Delegate
    {
        return new NativeDetour(fromMethod, toMethod.Method);
    }

    // ============================================================
    // 字段访问器 (使用表达式树)
    // ============================================================

    /// <summary>
    /// 为实例字段创建 Getter 和 Setter 委托（用于访问私有/受保护字段）
    /// </summary>
    /// <typeparam name="TInstance">包含该字段的实例类型</typeparam>
    /// <typeparam name="TField">字段的类型</typeparam>
    /// <param name="field">目标字段的 FieldInfo（通常通过反射获取）</param>
    /// <param name="getter">
    /// 生成的 Getter 委托：Func&lt;TInstance, TField&gt;
    /// 调用方式：TField value = getter(instance)
    /// </param>
    /// <param name="setter">
    /// 生成的 Setter 委托：Action&lt;TInstance, TField&gt;
    /// 调用方式：setter(instance, value)
    /// </param>
    /// <remarks>
    /// 使用表达式树编译生成委托，性能优于直接使用 FieldInfo.GetValue/SetValue。
    /// 生成的委托是强类型的，无需装箱/拆箱，适合高频调用的场景。
    /// </remarks>
    /// <example>
    /// <code>
    /// var field = typeof(Player).GetField("rollCounter", BindingFlags.NonPublic | BindingFlags.Instance);
    /// field.CreateAccessor&lt;Player, int&gt;(out var getter, out var setter);
    /// // 使用 getter(player) 获取值，使用 setter(player, 10) 设置值
    /// </code>
    /// </example>
    public static void CreateAccessor<TInstance, TField>(
        this FieldInfo field,
        out Func<TInstance, TField> getter,
        out Action<TInstance, TField> setter)
    {
        var instanceParam = Expression.Parameter(typeof(TInstance), "instance");

        getter = Expression.Lambda<Func<TInstance, TField>>(
            Expression.Field(instanceParam, field),
            instanceParam
        ).Compile();

        var valueParam = Expression.Parameter(typeof(TField), "value");
        setter = Expression.Lambda<Action<TInstance, TField>>(
            Expression.Assign(Expression.Field(instanceParam, field), valueParam),
            instanceParam,
            valueParam
        ).Compile();
    }

    /// <summary>
    /// 为静态字段创建 Getter 和 Setter 委托（用于访问私有/受保护静态字段）
    /// </summary>
    /// <typeparam name="TField">字段的类型</typeparam>
    /// <param name="field">目标静态字段的 FieldInfo（通常通过反射获取）</param>
    /// <param name="getter">
    /// 生成的 Getter 委托：Func&lt;TField&gt;
    /// 调用方式：TField value = getter()
    /// </param>
    /// <param name="setter">
    /// 生成的 Setter 委托：Action&lt;TField&gt;
    /// 调用方式：setter(value)
    /// </param>
    /// <remarks>
    /// 使用表达式树编译生成委托，性能优于直接使用 FieldInfo.GetValue/SetValue。
    /// 生成的委托是强类型的，无需装箱/拆箱，适合高频调用的场景。
    /// </remarks>
    /// <example>
    /// <code>
    /// var field = typeof(Futile).GetField("_mousePosition", BindingFlags.NonPublic | BindingFlags.Static);
    /// field.CreateStaticAccessor&lt;Vector3&gt;(out var getter, out var setter);
    /// // 使用 getter() 获取值，使用 setter(vector3) 设置值
    /// </code>
    /// </example>
    public static void CreateStaticAccessor<TField>(
        this FieldInfo field,
        out Func<TField> getter,
        out Action<TField> setter)
    {
        getter = Expression.Lambda<Func<TField>>(
            Expression.Field(null, field)
        ).Compile();

        var valueParam = Expression.Parameter(typeof(TField), "value");
        setter = Expression.Lambda<Action<TField>>(
            Expression.Assign(Expression.Field(null, field), valueParam),
            valueParam
        ).Compile();
    }
    
    // ============================================================
// 属性访问器 (使用表达式树)
// ============================================================

    /// <summary>
    /// 为实例属性创建 Getter 和 Setter 委托（用于访问私有/受保护的属性）
    /// </summary>
    /// <typeparam name="TInstance">包含该属性的实例类型</typeparam>
    /// <typeparam name="TProperty">属性的类型</typeparam>
    /// <param name="property">目标属性的 PropertyInfo</param>
    /// <param name="getter">生成的 Getter 委托</param>
    /// <param name="setter">生成的 Setter 委托</param>
    public static void CreateAccessor<TInstance, TProperty>(
        this PropertyInfo property,
        out Func<TInstance, TProperty> getter,
        out Action<TInstance, TProperty> setter)
    {
        var instanceParam = Expression.Parameter(typeof(TInstance), "instance");

        // Getter: instance => (TProperty)instance.Property
        getter = Expression.Lambda<Func<TInstance, TProperty>>(
            Expression.Property(instanceParam, property),
            instanceParam
        ).Compile();

        // Setter: (instance, value) => instance.Property = value
        var valueParam = Expression.Parameter(typeof(TProperty), "value");
        setter = Expression.Lambda<Action<TInstance, TProperty>>(
            Expression.Assign(Expression.Property(instanceParam, property), valueParam),
            instanceParam,
            valueParam
        ).Compile();
    }

    /// <summary>
    /// 为静态属性创建 Getter 和 Setter 委托（用于访问私有/受保护的静态属性）
    /// </summary>
    /// <typeparam name="TProperty">属性的类型</typeparam>
    /// <param name="property">目标静态属性的 PropertyInfo</param>
    /// <param name="getter">
    /// 生成的 Getter 委托：Func&lt;TProperty&gt;
    /// 调用方式：TProperty value = getter()
    /// </param>
    /// <param name="setter">
    /// 生成的 Setter 委托：Action&lt;TProperty&gt;
    /// 调用方式：setter(value)
    /// </param>
    /// <remarks>
    /// 使用表达式树编译生成委托，性能优于直接使用 PropertyInfo.GetValue/SetValue。
    /// 生成的委托是强类型的，无需装箱/拆箱，适合高频调用的场景。
    /// 仅适用于静态属性；若是实例属性请改用 <see cref="CreateAccessor{TInstance, TProperty}"/>。
    /// </remarks>
    /// <example>
    /// <code>
    /// var property = typeof(Futile).GetProperty("SomeStaticProp", BindingFlags.NonPublic | BindingFlags.Static);
    /// property.CreateStaticAccessor&lt;float&gt;(out var getter, out var setter);
    /// // 使用 getter() 获取值，使用 setter(value) 设置值
    /// </code>
    /// </example>
    public static void CreateStaticAccessor<TProperty>(
        this PropertyInfo property,
        out Func<TProperty> getter,
        out Action<TProperty> setter)
    {
        getter = Expression.Lambda<Func<TProperty>>(
            Expression.Property(null, property)
        ).Compile();

        var valueParam = Expression.Parameter(typeof(TProperty), "value");
        setter = Expression.Lambda<Action<TProperty>>(
            Expression.Assign(Expression.Property(null, property), valueParam),
            valueParam
        ).Compile();
    }

    /// <summary>
    /// 为静态属性创建只读 Getter 委托（用于无 setter 的只读静态属性）
    /// </summary>
    /// <typeparam name="TProperty">属性的类型</typeparam>
    /// <param name="property">目标静态属性的 PropertyInfo</param>
    /// <returns>
    /// 生成的 Getter 委托：Func&lt;TProperty&gt;
    /// 调用方式：TProperty value = getter()
    /// </returns>
    /// <remarks>
    /// 与 <see cref="CreateStaticAccessor{TProperty}"/> 不同，此方法只生成 getter，
    /// 适用于没有公开 setter 的只读静态属性（如计算属性）。
    /// </remarks>
    public static Func<TProperty> CreateStaticGetter<TProperty>(this PropertyInfo property)
    {
        return Expression.Lambda<Func<TProperty>>(
            Expression.Property(null, property)
        ).Compile();
    }
}