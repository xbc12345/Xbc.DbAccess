using System.Collections.Concurrent;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 数据库值转换器注册表，管理全局自定义数据库值转换器，支持按类型注册和查找转换器，同类型重复注册覆盖先前注册。
    /// <para>全局转换器的优先级低于列级自定义转换器（[Column(ConverterType)]），高于默认类型转换；注册变更立即生效。</para>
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

        // 注册表版本号：注册/取消注册/清空时递增（Interlocked 保证跨线程单调递增），
        // 供实体映射缓存纳入键，使版本变化后旧版本键下的缓存条目自然失效
        private static int version;

        /// <summary>
        /// 获取注册表的当前版本号。注册、取消注册或清空操作使其递增（未发生实际变更的操作不递增）。
        /// <para>实体映射缓存键纳入该版本号，消除「编译期间注册变更、旧语义委托回写缓存」的竞态窗口。</para>
        /// </summary>
        internal static int Version => version;

        /// <summary>
        /// 注册表发生变更（注册、取消注册、清空）后触发的事件。
        /// <para>由供框架内部（如实体映射委托缓存）订阅，在转换器变更时联动失效已固化的缓存。</para>
        /// </summary>
        internal static event Action Changed;

        /// <summary>
        /// 触发注册表变更事件。
        /// </summary>
        private static void OnChanged()
        {
            Changed?.Invoke();
        }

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

            var key = ResolveKey(typeof(T));

            // from 侧不做 DBNull 转换：数据库 NULL 原样进入转换器委托，由转换器实现决定处置
            //（转换器列经 GetValue 读取，ProviderException 策略下框架不预检 NULL，与列级转换器一致）
            fromDbValueConverters[key] = dbValue => converter.ConvertFrom(dbValue);

            // null/DBNull 统一转为 DBNull.Value（单例）：null 进转换器会对可空值类型拆箱抛 NullReferenceException，
            // DBNull 误传（手工调用方混淆输入域）同样不进转换器委托
            toDbValueConverters[key] = value => value == null || value is DBNull ? DBNull.Value : converter.ConvertTo((T)value);

            // 先写字典再递增版本（Interlocked 为全屏障）：读到新版本的线程必然看到已完成的字典写入
            Interlocked.Increment(ref version);
            OnChanged();
        }

        /// <summary>
        /// 以双向委托注册目标属性类型的全局数据库值转换器，免实现类的便捷重载，NULL 处置与版本联动行为与实例重载一致。
        /// </summary>
        /// <typeparam name="T">目标属性类型。可空类型按基础类型注册（与查询侧的解包规则一致，
        /// <c>Register&lt;int?&gt;</c> 与 <c>Register&lt;int&gt;</c> 互为同键）。</typeparam>
        /// <param name="convertFrom">数据库值转换为属性类型值的委托，不能为 null。数据库 NULL 会以 <see cref="DBNull.Value"/> 原样到达，须自行处理。</param>
        /// <param name="convertTo">属性类型值转换为数据库值的委托，不能为 null。null 属性值由框架统一映射为 <see cref="DBNull"/>，不会到达本委托。</param> 
        public static void Register<T>(Func<object, T> convertFrom, Func<T, object> convertTo)
        {
            Guard.ThrowIfNull(convertFrom, nameof(convertFrom));
            Guard.ThrowIfNull(convertTo, nameof(convertTo));

            var key = ResolveKey(typeof(T));

            // from 侧不做 DBNull 转换：数据库 NULL 原样进入委托，由委托实现决定处置（与转换器实例重载一致）
            fromDbValueConverters[key] = dbValue => convertFrom(dbValue);

            // null/DBNull 统一转为 DBNull.Value（单例），与转换器实例重载同款
            toDbValueConverters[key] = value => value == null || value is DBNull ? DBNull.Value : convertTo((T)value);

            // 先写字典再递增版本（Interlocked 为全屏障）：读到新版本的线程必然看到已完成的字典写入
            Interlocked.Increment(ref version);
            OnChanged();
        }

        /// <summary>
        /// 取消注册目标属性类型的全局数据库值转换器，未注册时无操作（不递增版本、不触发变更事件）。
        /// </summary>
        /// <typeparam name="T">目标属性类型。可空类型按基础类型解析（与注册规则一致）。</typeparam>
        public static void Unregister<T>()
        {
            // 仅在确实移除了转换器时才递增版本并触发变更事件，避免无谓的映射缓存失效
            var key = ResolveKey(typeof(T));
            var removedFrom = fromDbValueConverters.TryRemove(key, out _);
            var removedTo = toDbValueConverters.TryRemove(key, out _);

            if (removedFrom || removedTo)
            {
                Interlocked.Increment(ref version);
                OnChanged();
            }
        }

        /// <summary>
        /// 获取数据库值转换为属性类型的转换器委托，未注册时返回 null。
        /// </summary>
        /// <param name="type">目标属性类型（可空类型按基础类型查表，与注册规则一致）。</param>
        public static Func<object, object> GetFromDbValueConverter(Type type)
        {
            Guard.ThrowIfNull(type, nameof(type));

            var key = ResolveKey(type);
            fromDbValueConverters.TryGetValue(key, out var converter);
            return converter;
        }

        /// <summary>
        /// 获取属性类型转换为数据库值的转换器委托，未注册时返回 null。
        /// </summary>
        /// <param name="type">源属性类型（可空类型按基础类型查表，与注册规则一致）。</param>
        public static Func<object, object> GetToDbValueConverter(Type type)
        {
            Guard.ThrowIfNull(type, nameof(type));

            var key = ResolveKey(type);
            toDbValueConverters.TryGetValue(key, out var converter);
            return converter;
        }

        /// <summary>
        /// 解析注册表键：可空值类型解包为基础类型。
        /// <para>注册/注销与查询共用此规则，框架内全部查询侧均以解包后的基础类型查表，
        /// 注册侧若以原样可空类型作键会永不命中，转换器静默失效。</para>
        /// </summary>
        private static Type ResolveKey(Type type)
        {
            return Nullable.GetUnderlyingType(type) ?? type;
        }

        /// <summary>
        /// 清空所有注册的转换器，注册表为空时无操作（不递增版本、不触发变更事件）。
        /// </summary>
        public static void Clear()
        {
            // 空表时无需递增版本与触发变更事件，避免无谓的映射缓存失效
            if (fromDbValueConverters.Count == 0 && toDbValueConverters.Count == 0)
                return;

            fromDbValueConverters.Clear();
            toDbValueConverters.Clear();
            Interlocked.Increment(ref version);
            OnChanged();
        }
    }
}
