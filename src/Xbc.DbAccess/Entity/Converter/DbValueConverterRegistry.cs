using System.Collections.Concurrent;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 数据库值转换器注册表，管理全局自定义数据库值转换器，支持按类型注册和查找转换器，同类型重复注册覆盖先前注册。
    /// <para>全局转换器的优先级低于列级自定义转换器（[Column(ConverterType)]），高于默认类型转换。</para>
    /// <para><b>谓词语义</b>：存储值与属性值可能不同，包裹列的谓词语义一致性由转换器实现方保证。
    /// 值域谓词（等值/比较/IN/判空/字符串变换/LIKE）的比较值经转换链与存储值同域比较；
    /// 计数域谓词（Length/日期部分/Math）的数值比较值原样绑定，SQL 函数作用于存储值，
    /// 与列级转换器（<see cref="ColumnAttribute.ConverterType"/>）语义一致。</para>
    /// </summary>
    public static class DbValueConverterRegistry
    {
        // 数据库值到属性值的转换器缓存：目标类型 -> 转换器委托
        private static readonly ConcurrentDictionary<Type, Func<object, object>> fromDbValueConverters
            = new ConcurrentDictionary<Type, Func<object, object>>();

        // 属性值到数据库值的转换器缓存：目标类型 -> 转换器委托
        private static readonly ConcurrentDictionary<Type, Func<object, object>> toDbValueConverters
            = new ConcurrentDictionary<Type, Func<object, object>>();

        // 0=开放注册，1=已冻结（首次读取后）；volatile 访问保证跨线程可见
        private static int frozen;

        /// <summary>
        /// 注册目标属性类型的全局数据库值转换器（实例形态）。
        /// </summary>
        /// <typeparam name="T">目标属性类型。可空类型按基础类型注册（与查询侧的解包规则一致，
        /// <c>Register&lt;int?&gt;</c> 与 <c>Register&lt;int&gt;</c> 互为同键）。</typeparam>
        /// <param name="converter">转换器实例，不能为 null。实例被多线程共享调用，实现须无状态或自行保证线程安全。</param>
        /// <remarks>
        /// 数据库 NULL 不做预转换：读取侧 <c>ConvertFrom</c> 原样收到 <see cref="DBNull.Value"/>（非可空值类型属性声明
        /// ProviderException 等不检查 NULL 的策略时），实现需自行处理 NULL（返回默认值或抛出带上下文的异常）；
        /// 属性值侧 <c>ConvertTo</c> 的 null 由框架统一映射为 <see cref="DBNull"/>，不会到达转换器。
        /// </remarks>
        public static void Register<T>(IDbValueConverter<T> converter)
        {
            Guard.ThrowIfNull(converter, nameof(converter));
            ThrowIfFrozen();

            var key = ResolveKey(typeof(T));

            // from 侧不做 DBNull 转换：数据库 NULL 原样进入转换器委托，由转换器实现决定处置
            //（转换器列经 GetValue 读取，ProviderException 策略下框架不预检 NULL，与列级转换器一致）
            fromDbValueConverters[key] = dbValue => converter.ConvertFrom(dbValue);

            // null/DBNull 统一转为 DBNull.Value（单例）：null 进转换器会对可空值类型拆箱抛 NullReferenceException，
            // DBNull 误传（手工调用方混淆输入域）同样不进转换器委托
            toDbValueConverters[key] = value => value == null || value is DBNull ? DBNull.Value : converter.ConvertTo((T)value);
        }

        /// <summary>
        /// 以双向委托注册目标属性类型的全局数据库值转换器，免实现类的便捷重载，NULL 处置语义与实例重载一致。
        /// </summary>
        /// <typeparam name="T">目标属性类型。可空类型按基础类型注册（与查询侧的解包规则一致，
        /// <c>Register&lt;int?&gt;</c> 与 <c>Register&lt;int&gt;</c> 互为同键）。</typeparam>
        /// <param name="convertFrom">数据库值转换为属性类型值的委托，不能为 null。数据库 NULL 会以 <see cref="DBNull.Value"/> 原样到达，须自行处理。</param>
        /// <param name="convertTo">属性类型值转换为数据库值的委托，不能为 null。null 属性值由框架统一映射为 <see cref="DBNull"/>，不会到达本委托。</param>
        public static void Register<T>(Func<object, T> convertFrom, Func<T, object> convertTo)
        {
            Guard.ThrowIfNull(convertFrom, nameof(convertFrom));
            Guard.ThrowIfNull(convertTo, nameof(convertTo));
            ThrowIfFrozen();

            var key = ResolveKey(typeof(T));

            // from 侧不做 DBNull 转换：数据库 NULL 原样进入委托，由委托实现决定处置（与转换器实例重载一致）
            fromDbValueConverters[key] = dbValue => convertFrom(dbValue);

            // null/DBNull 统一转为 DBNull.Value（单例），与转换器实例重载一致
            toDbValueConverters[key] = value => value == null || value is DBNull ? DBNull.Value : convertTo((T)value);
        }

        /// <summary>
        /// 取消注册目标属性类型的全局数据库值转换器，未注册时无操作。
        /// </summary>
        /// <typeparam name="T">目标属性类型。可空类型按基础类型解析（与注册规则一致）。</typeparam>
        public static void Unregister<T>()
        {
            ThrowIfFrozen();

            var key = ResolveKey(typeof(T));
            fromDbValueConverters.TryRemove(key, out _);
            toDbValueConverters.TryRemove(key, out _);
        }

        /// <summary>
        /// 获取数据库值转换为属性类型的转换器委托，未注册时返回 null。首次读取即冻结注册表。
        /// </summary>
        /// <param name="type">目标属性类型（可空类型按基础类型查表，与注册规则一致）。</param>
        public static Func<object, object> GetFromDbValueConverter(Type type)
        {
            Guard.ThrowIfNull(type, nameof(type));

            Freeze();
            fromDbValueConverters.TryGetValue(ResolveKey(type), out var converter);
            return converter;
        }

        /// <summary>
        /// 获取属性类型转换为数据库值的转换器委托，未注册时返回 null。首次读取即冻结注册表。
        /// </summary>
        /// <param name="type">源属性类型（可空类型按基础类型查表，与注册规则一致）。</param>
        public static Func<object, object> GetToDbValueConverter(Type type)
        {
            Guard.ThrowIfNull(type, nameof(type));

            Freeze();
            toDbValueConverters.TryGetValue(ResolveKey(type), out var converter);
            return converter;
        }

#if DEBUG
        /// <summary>
        /// 重置注册表为开放状态并清空全部注册，仅供测试与诊断使用。
        /// </summary>
        internal static void Reset()
        {
            Volatile.Write(ref frozen, 0);
            fromDbValueConverters.Clear();
            toDbValueConverters.Clear();
        }
#endif

        /// <summary>
        /// 解析注册表键，可空值类型解包为基础类型（注册/注销/查询共用，保证两侧命中同键）。
        /// </summary>
        private static Type ResolveKey(Type type)
        {
            return Nullable.GetUnderlyingType(type) ?? type;
        }

        /// <summary>
        /// 首次读取即冻结，冻结后注册/注销一律抛出。
        /// </summary>
        private static void Freeze()
        {
            if (Volatile.Read(ref frozen) == 0)
                Volatile.Write(ref frozen, 1);
        }

        /// <summary>
        /// 冻结后拒绝注册/注销，报错指引在启动期完成注册。
        /// </summary>
        private static void ThrowIfFrozen()
        {
            if (Volatile.Read(ref frozen) == 1)
                throw new InvalidOperationException("全局转换器注册表已冻结，注册/注销仅可在首次映射使用前进行，请在应用启动期完成注册。");
        }
    }
}
