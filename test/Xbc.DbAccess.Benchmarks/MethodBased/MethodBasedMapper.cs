using System.Collections.Concurrent;
using System.Data.Common;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;

namespace Xbc.DbAccess.Benchmarks.MethodBased
{
    /// <summary>
    /// 普通方法版实体映射器（零表达式树编译），对照 <see cref="Entity.Mapper.EntityMapperCore"/> 的表达式编译形态。
    /// <para>逻辑全部承载于普通方法：构建期按属性类型 switch 分发到强类型读取 lambda（编译器生成，非运行时编译），
    /// 行级骨架为普通方法循环列委托数组；NULL 策略规则与框架 <c>ResolveDbNullHandling</c> 一致
    /// （引用类型/可空值类型 → SkipAssignment 检查后赋值，非可空值类型 → ProviderException 直读）。</para>
    /// <para>两个变体：<see cref="Variant.Typed"/> 用 IL Emit 生成 <c>Action&lt;object, object&gt;</c> setter
    /// （与 Dapper 相同的技术，值类型在 setter 的 object 参数边界装箱）；
    /// <see cref="Variant.Reflection"/> 完全不用生成代码，<c>PropertyInfo.SetValue</c> 反射赋值（「彻底不用表达式」的朴素形态）。</para>
    /// <para>注意：FakeDbDataReader 的行数据以 object[] 存储，强类型 getter 为拆箱、GetValue 为零拷贝引用传递，
    /// 与真实提供程序（解析后栈上产值）相比，本环境下 object 边界的装箱劣势被低估，差距方向不变、幅度偏保守。</para>
    /// </summary>
    /// <typeparam name="T">实体类型。</typeparam>
    public static class MethodBasedMapper<T> where T : new()
    {
        /// <summary>
        /// 映射器变体。
        /// </summary>
        public enum Variant
        {
            /// <summary>IL Emit object setter + 普通方法逻辑（值类型在 setter 的 object 边界装箱）。</summary>
            Typed,

            /// <summary>IL Emit 强类型 setter + 普通方法逻辑（零装箱，逻辑搬方法的零装箱形态）。</summary>
            TypedStrong,

            /// <summary>PropertyInfo.SetValue 反射赋值（彻底不用生成代码的朴素形态）。</summary>
            Reflection
        }

        /// <summary>
        /// 列读取委托：从读取器指定列读值并赋给实体属性（含 NULL 策略处理）。
        /// </summary>
        private delegate void ColumnReader(DbDataReader reader, int ordinal, T entity);

        /// <summary>
        /// 预构建的行映射计划：列委托数组 + 对应列序号。
        /// </summary>
        private sealed class Plan
        {
            public ColumnReader[] Readers;
            public int[] Ordinals;
        }

        private static readonly ConcurrentDictionary<string, Plan> TypedPlans = new ConcurrentDictionary<string, Plan>();
        private static readonly ConcurrentDictionary<string, Plan> TypedStrongPlans = new ConcurrentDictionary<string, Plan>();
        private static readonly ConcurrentDictionary<string, Plan> ReflectionPlans = new ConcurrentDictionary<string, Plan>();

        /// <summary>
        /// 将数据读取器的全部行映射为实体列表。计划按读取器架构缓存，首次访问构建。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="variant">映射器变体。</param>
        /// <returns>实体列表。</returns>
        public static List<T> MapList(DbDataReader reader, Variant variant)
        {
            var plans = variant == Variant.Typed
                ? TypedPlans
                : variant == Variant.TypedStrong ? TypedStrongPlans : ReflectionPlans;
            var key = BuildSchemaKey(reader);
            if (!plans.TryGetValue(key, out var plan))
            {
                plan = BuildPlan(reader, variant);
                plans[key] = plan;
            }

            var list = new List<T>();
            var readers = plan.Readers;
            var ordinals = plan.Ordinals;
            while (reader.Read())
            {
                var entity = new T();
                for (int i = 0; i < readers.Length; i++)
                    readers[i](reader, ordinals[i], entity);
                list.Add(entity);
            }

            return list;
        }

        /// <summary>
        /// 计算读取器架构键（列名 + 字段类型序列），区分不同结果集架构的映射计划。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <returns>架构键。</returns>
        private static string BuildSchemaKey(DbDataReader reader)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < reader.FieldCount; i++)
                sb.Append(reader.GetName(i)).Append(':').Append(reader.GetFieldType(i).Name).Append(';');
            return sb.ToString();
        }

        /// <summary>
        /// 构建行映射计划：按读取器列名匹配实体属性，逐列构建读取委托。
        /// </summary>
        /// <param name="reader">数据读取器。</param>
        /// <param name="variant">映射器变体。</param>
        /// <returns>行映射计划。</returns>
        private static Plan BuildPlan(DbDataReader reader, Variant variant)
        {
            var props = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
                .ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);

            var readers = new List<ColumnReader>();
            var ordinals = new List<int>();
            for (int i = 0; i < reader.FieldCount; i++)
            {
                if (!props.TryGetValue(reader.GetName(i), out var prop))
                    continue;
                readers.Add(variant == Variant.Typed
                    ? BuildTypedColumnReader(prop)
                    : variant == Variant.TypedStrong
                        ? BuildTypedStrongColumnReader(prop)
                        : BuildReflectionColumnReader(prop));
                ordinals.Add(i);
            }

            return new Plan { Readers = readers.ToArray(), Ordinals = ordinals.ToArray() };
        }

        /// <summary>
        /// 构建 Typed 变体的列读取委托：IL Emit setter + 按属性类型分发的强类型读取 lambda，
        /// NULL 策略与框架 <c>ResolveDbNullHandling</c> 对齐。
        /// </summary>
        /// <param name="prop">实体属性。</param>
        /// <returns>列读取委托。</returns>
        private static ColumnReader BuildTypedColumnReader(PropertyInfo prop)
        {
            var propType = prop.PropertyType;
            var underlying = Nullable.GetUnderlyingType(propType);
            bool canHoldNull = underlying != null || !propType.IsValueType;
            var setter = EmitSetter(prop);
            var readType = underlying ?? propType;

            // 引用类型与可空值类型：SkipAssignment（检查后赋值），与框架 Default 解析规则一致
            if (canHoldNull)
            {
                if (readType == typeof(string))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetString(o)); };
                if (readType == typeof(byte[]))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetValue(o)); };
                if (readType == typeof(DateTime))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetDateTime(o)); };
                if (readType == typeof(int))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetInt32(o)); };
                if (readType == typeof(long))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetInt64(o)); };
                if (readType == typeof(decimal))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetDecimal(o)); };
                if (readType == typeof(double))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetDouble(o)); };
                if (readType == typeof(bool))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetBoolean(o)); };
                if (readType == typeof(Guid))
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetGuid(o)); };
            }

            // 非可空值类型：ProviderException 直读（不做 IsDBNull 预检，NULL 由读取通道抛出），与框架一致
            if (readType == typeof(int))
                return (r, o, e) => setter(e, r.GetInt32(o));
            if (readType == typeof(long))
                return (r, o, e) => setter(e, r.GetInt64(o));
            if (readType == typeof(decimal))
                return (r, o, e) => setter(e, r.GetDecimal(o));
            if (readType == typeof(double))
                return (r, o, e) => setter(e, r.GetDouble(o));
            if (readType == typeof(bool))
                return (r, o, e) => setter(e, r.GetBoolean(o));
            if (readType == typeof(DateTime))
                return (r, o, e) => setter(e, r.GetDateTime(o));
            if (readType == typeof(Guid))
                return (r, o, e) => setter(e, r.GetGuid(o));

            throw new NotSupportedException($"普通方法版映射器不支持的属性类型：{propType}（属性 '{prop.Name}'）。");
        }

        /// <summary>
        /// 构建 TypedStrong 变体的列读取委托：强类型 IL Emit setter（零装箱）+ 按属性类型分发的强类型读取 lambda，
        /// NULL 策略与框架 <c>ResolveDbNullHandling</c> 对齐。与 Typed 变体的唯一差异是 setter 不经 object 边界。
        /// </summary>
        /// <param name="prop">实体属性。</param>
        /// <returns>列读取委托。</returns>
        private static ColumnReader BuildTypedStrongColumnReader(PropertyInfo prop)
        {
            var propType = prop.PropertyType;
            var underlying = Nullable.GetUnderlyingType(propType);
            bool canHoldNull = underlying != null || !propType.IsValueType;
            var readType = underlying ?? propType;

            // 引用类型与可空值类型：SkipAssignment（检查后赋值），与框架 Default 解析规则一致
            if (canHoldNull)
            {
                if (readType == typeof(string))
                {
                    var setter = EmitStrongSetter<string>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetString(o)); };
                }
                if (readType == typeof(byte[]))
                {
                    var setter = EmitStrongSetter<byte[]>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, (byte[])r.GetValue(o)); };
                }
                if (readType == typeof(DateTime))
                {
                    var setter = EmitStrongSetter<DateTime?>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetDateTime(o)); };
                }
                if (readType == typeof(int))
                {
                    var setter = EmitStrongSetter<int?>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetInt32(o)); };
                }
                if (readType == typeof(long))
                {
                    var setter = EmitStrongSetter<long?>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetInt64(o)); };
                }
                if (readType == typeof(decimal))
                {
                    var setter = EmitStrongSetter<decimal?>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetDecimal(o)); };
                }
                if (readType == typeof(double))
                {
                    var setter = EmitStrongSetter<double?>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetDouble(o)); };
                }
                if (readType == typeof(bool))
                {
                    var setter = EmitStrongSetter<bool?>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetBoolean(o)); };
                }
                if (readType == typeof(Guid))
                {
                    var setter = EmitStrongSetter<Guid?>(prop);
                    return (r, o, e) => { if (!r.IsDBNull(o)) setter(e, r.GetGuid(o)); };
                }
            }

            // 非可空值类型：ProviderException 直读（不做 IsDBNull 预检，NULL 由读取通道抛出），与框架一致
            if (readType == typeof(int))
            {
                var setter = EmitStrongSetter<int>(prop);
                return (r, o, e) => setter(e, r.GetInt32(o));
            }
            if (readType == typeof(long))
            {
                var setter = EmitStrongSetter<long>(prop);
                return (r, o, e) => setter(e, r.GetInt64(o));
            }
            if (readType == typeof(decimal))
            {
                var setter = EmitStrongSetter<decimal>(prop);
                return (r, o, e) => setter(e, r.GetDecimal(o));
            }
            if (readType == typeof(double))
            {
                var setter = EmitStrongSetter<double>(prop);
                return (r, o, e) => setter(e, r.GetDouble(o));
            }
            if (readType == typeof(bool))
            {
                var setter = EmitStrongSetter<bool>(prop);
                return (r, o, e) => setter(e, r.GetBoolean(o));
            }
            if (readType == typeof(DateTime))
            {
                var setter = EmitStrongSetter<DateTime>(prop);
                return (r, o, e) => setter(e, r.GetDateTime(o));
            }
            if (readType == typeof(Guid))
            {
                var setter = EmitStrongSetter<Guid>(prop);
                return (r, o, e) => setter(e, r.GetGuid(o));
            }

            throw new NotSupportedException($"普通方法版映射器不支持的属性类型：{propType}（属性 '{prop.Name}'）。");
        }

        /// <summary>
        /// 构建 Reflection 变体的列读取委托：GetValue 读取 + <see cref="PropertyInfo.SetValue"/> 反射赋值，完全不用生成代码。
        /// </summary>
        /// <param name="prop">实体属性。</param>
        /// <returns>列读取委托。</returns>
        private static ColumnReader BuildReflectionColumnReader(PropertyInfo prop)
        {
            var propType = prop.PropertyType;
            var underlying = Nullable.GetUnderlyingType(propType);
            bool canHoldNull = underlying != null || !propType.IsValueType;

            if (canHoldNull)
                return (r, o, e) => { if (!r.IsDBNull(o)) prop.SetValue(e, r.GetValue(o)); };
            return (r, o, e) => prop.SetValue(e, r.GetValue(o));
        }

        /// <summary>
        /// 以 IL Emit 生成属性的强类型 setter（<c>Action&lt;T, TVal&gt;</c>，零 object 边界装箱）。
        /// 非可空值类型经 <c>Unbox_Any</c>，引用类型经 <c>Castclass</c>，可空值类型值已为 Nullable 形态直接传递。
        /// </summary>
        /// <typeparam name="TVal">委托值参数类型（非可空值类型为读取类型；可空列为属性可空类型）。</typeparam>
        /// <param name="prop">实体属性。</param>
        /// <returns>强类型 setter 委托。</returns>
        private static Action<T, TVal> EmitStrongSetter<TVal>(PropertyInfo prop)
        {
            var method = new DynamicMethod(
                "SetS_" + prop.Name,
                typeof(void),
                new[] { typeof(T), typeof(TVal) },
                typeof(MethodBasedMapper<T>));
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            // 委托参数 TVal 与属性 setter 参数类型一致（强类型值已在栈上），无需任何转换
            il.Emit(OpCodes.Callvirt, prop.GetSetMethod(true));
            il.Emit(OpCodes.Ret);
            return method.CreateDelegate<Action<T, TVal>>();
        }

        /// <summary>
        /// 以 IL Emit 生成属性的 <c>Action&lt;object, object&gt;</c> setter（与 Dapper 相同的技术）。
        /// 值类型属性在 object 参数边界装箱/拆箱。
        /// </summary>
        /// <param name="prop">实体属性。</param>
        /// <returns>setter 委托。</returns>
        private static Action<object, object> EmitSetter(PropertyInfo prop)
        {
            var method = new DynamicMethod(
                "Set_" + prop.Name,
                typeof(void),
                new[] { typeof(object), typeof(object) },
                typeof(MethodBasedMapper<T>));
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, prop.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            var propertyType = prop.PropertyType;
            il.Emit(propertyType.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, propertyType);
            il.Emit(OpCodes.Callvirt, prop.GetSetMethod(true));
            il.Emit(OpCodes.Ret);
            return method.CreateDelegate<Action<object, object>>();
        }
    }
}
