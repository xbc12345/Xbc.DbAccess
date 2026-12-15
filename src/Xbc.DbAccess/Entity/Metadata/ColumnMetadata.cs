using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体属性与数据库列的映射单元，承载列配置（列名、主键/自增列、<c>DbType</c>、DBNull 处理）
    /// 与属性行为（编译的读写委托、初始值、转换器链、自增 ID 回填）。
    /// </summary>
    internal sealed class ColumnMetadata
    {
        /// <summary>
        /// 值类型默认值缓存，避免默认值判定热路径的反射分配。
        /// </summary>
        private static readonly ConcurrentDictionary<Type, object> DefaultValueCache = new ConcurrentDictionary<Type, object>();

        private readonly Func<object, object> getValueFunc;// 编译的属性读取委托，替代反射 GetValue
        private readonly Action<object, object> setValueFunc;// 编译的属性写入委托，替代反射 SetValue

        /// <summary>
        /// 属性名。
        /// </summary>
        public string PropertyName { get; }

        /// <summary>
        /// 属性类型。
        /// </summary>
        public Type PropertyType { get; }

        /// <summary>
        /// 属性类型为可空值类型时为其基础类型，否则为 null。
        /// </summary>
        public Type UnderlyingType { get; }

        /// <summary>
        /// 列名。
        /// </summary>
        public string ColumnName { get; }

        /// <summary>
        /// 是否为主键。
        /// </summary>
        public bool IsPrimaryKey { get; }

        /// <summary>
        /// 是否为自增列。
        /// </summary>
        public bool IsIdentity { get; }

        /// <summary>
        /// 是否为乐观并发令牌列。
        /// </summary>
        public bool IsConcurrencyToken { get; }

        /// <summary>
        /// 实际生效的 DBNull 处理策略（构建期解析后的值，声明值由 <see cref="ColumnAttribute.DbNullHandling"/> 承载）。
        /// <para>声明 <see cref="DbNullHandling.Default"/> 时按属性类型自动选择：可空类型与引用类型为 <see cref="DbNullHandling.SkipAssignment"/>，
        /// 非可空值类型为 <see cref="DbNullHandling.ProviderException"/>（不调用 IsDBNull 省去逐行预检，NULL 失败形态由读取通道决定）；</para>
        /// <para>声明 <see cref="DbNullHandling.ProviderException"/> 但属性能持有 null（NULL 是其合法值）时退化为 <see cref="DbNullHandling.SkipAssignment"/>。</para>
        /// </summary>
        public DbNullHandling DbNullHandling { get; }

        /// <summary>
        /// 属性声明处的初始值，用于 <see cref="DbNullHandling.SkipAssignment"/> 的空值保持场景。
        /// </summary>
        public object InitialValue { get; }

        /// <summary>
        /// 数据库列类型（参数绑定时沿用的 <c>DbType</c> 声明）；未指定时由提供程序按绑定值推断。
        /// </summary>
        public DbType? DbType { get; }

        /// <summary>
        /// 自定义类型转换器类型，配置契约与谓词语义见 <see cref="ColumnAttribute.ConverterType"/>。
        /// </summary>
        public Type ConverterType { get; }

        /// <summary>
        /// 自定义类型转换器实例（构建元数据时创建，读写路径共用）。
        /// </summary>
        public object ConverterInstance { get; }

        /// <summary>
        /// 自定义类型转换器的读取转换方法（映射委托编译期经表达式树直调，写侧对应物为 <see cref="ConvertToFunc"/>）。
        /// </summary>
        public MethodInfo ConvertFromMethod { get; }

        /// <summary>
        /// 编译的转换器写入调用委托，替代反射 Invoke；未配置列级转换器时为 null。
        /// </summary>
        public Func<object, object> ConvertToFunc { get; }

        /// <summary>
        /// 枚举列是否以名称字符串存储（写入 <see cref="Enum.ToString()"/>，读取时按名称解析）。
        /// </summary>
        public bool EnumAsString { get; }

        /// <summary>
        /// 列是否以 JSON 文本存储复杂类型属性（写入时序列化字符串，读取时按属性类型反序列化）。
        /// </summary>
        public bool IsJson { get; }

        /// <summary>
        /// 列的存储值是否经转换器变换（列级 <c>[Column(ConverterType)]</c> 或全局注册），此时存储值与属性值不同。
        /// </summary>
        public bool HasConverterTransform => ConverterType != null
            || DbValueConverterRegistry.GetToDbValueConverter(UnderlyingType ?? PropertyType) != null;

        /// <summary>
        /// 全量装配构造，全部依赖在构造前备齐（出生即完整）。
        /// </summary>
        internal ColumnMetadata(PropertyInfo propertyInfo,
            Type underlyingType,
            string columnName,
            bool isPrimaryKey,
            bool isIdentity,
            bool isConcurrencyToken,
            DbNullHandling dbNullHandling,
            object initialValue,
            DbType? dbType,
            Type converterType,
            object converterInstance,
            MethodInfo convertFromMethod,
            Func<object, object> convertToFunc,
            bool enumAsString,
            bool isJson)
        {
            // 构建时编译属性读写委托，替代调用时的反射 GetValue/SetValue（写路径与装配路径的性能优化），每个属性仅编译一次
            getValueFunc = ReflectionHelper.CompilePropertyGetter(propertyInfo);
            setValueFunc = ReflectionHelper.CompilePropertySetter(propertyInfo);

            PropertyName = propertyInfo.Name;
            PropertyType = propertyInfo.PropertyType;
            UnderlyingType = underlyingType;
            ColumnName = columnName;
            IsPrimaryKey = isPrimaryKey;
            IsIdentity = isIdentity;
            IsConcurrencyToken = isConcurrencyToken;
            DbNullHandling = dbNullHandling;
            InitialValue = initialValue;
            DbType = dbType;
            ConverterType = converterType;
            ConverterInstance = converterInstance;
            ConvertFromMethod = convertFromMethod;
            ConvertToFunc = convertToFunc;
            EnumAsString = enumAsString;
            IsJson = isJson;
        }

        /// <summary>
        /// 读取属性的 .NET 原值。
        /// </summary>
        /// <param name="entity">实体实例。</param>
        public object GetValue(object entity)
        {
            return getValueFunc(entity);
        }

        /// <summary>
        /// 将 .NET 原值直接设置到属性。
        /// </summary>
        /// <param name="entity">实体实例。</param>
        /// <param name="value">要设置的值。</param>
        public void SetValue(object entity, object value)
        {
            setValueFunc(entity, value);
        }

        /// <summary>
        /// 判断实体上本列的属性值是否为该列类型的默认值（int 的 0、int? 的 0 与 null、引用类型的 null 等）。
        /// </summary>
        /// <param name="entity">实体实例。</param>
        public bool IsDefaultValue(object entity)
        {
            var value = getValueFunc(entity);
            if (value == null)
                return true;

            var type = UnderlyingType ?? PropertyType;
            if (type.IsValueType)
                return value.Equals(DefaultValueCache.GetOrAdd(type, Activator.CreateInstance));

            return false;
        }

        /// <summary>
        /// 回填插入后的自增 ID 到实体，仅在数值类型间做兼容转换后直接赋值，不走转换器链。
        /// </summary>
        /// <param name="entity">实体实例。</param>
        /// <param name="dbValue">数据库返回的自增 ID，为 null 或 DBNull 时抛出异常。</param>
        public void BackfillIdentity(object entity, object dbValue)
        {
            // 取回结果为空属于取回失败（正常路径下插入失败会直接抛异常），显式失败避免把 null 写入实体
            if (dbValue == null || dbValue == DBNull.Value)
                throw new InvalidOperationException($"自增列 '{ColumnName}' 的取回结果为空，无法回填自增 ID。");

            // 部分提供程序的自增 ID 读取结果与属性类型不一致（如 SQLite LAST_INSERT_ROWID() 恒返回 Int64），需在数值类型间做兼容转换后再赋值
            if (!PropertyType.IsInstanceOfType(dbValue) && dbValue is IConvertible)
                dbValue = Convert.ChangeType(dbValue, UnderlyingType ?? PropertyType);

            setValueFunc(entity, dbValue);
        }

        /// <summary>
        /// 读取实体属性值并经 <see cref="ConvertToDb"/> 转换为数据库值。
        /// </summary>
        /// <param name="entity">实体实例。</param>
        public object GetValueForDb(object entity)
        {
            var propertyValue = getValueFunc(entity);
            return ConvertToDb(propertyValue);
        }

        /// <summary>
        /// 将属性值转换为数据库值；主键/自增/并发令牌列的值由框架直接读写、非 null 原样返回，
        /// 非主键列依次应用列级存储开关（EnumAsString/IsJson，与 ConverterType 三者互斥）、转换器（列级显式优先于全局注册）与标准类型对齐。
        /// <para>以 internal 开放仅是供谓词翻译的 LIKE 通路取转换中间产物继续加工；参数化消费统一经 <see cref="CreateParameterForProperty(IDbParameterBuilder, string, object)"/>。</para>
        /// </summary>
        /// <param name="propertyValue">属性值。</param>
        internal object ConvertToDb(object propertyValue)
        {
            // null 统一转 DBNull
            if (propertyValue == null)
                return DBNull.Value;

            // 主键/自增/并发令牌列由框架直接读写（主键流转、令牌生成、自增回填），跳过转换链；
            // 构建期虽禁配列级转换器，全局注册仍可能按类型误命中（整数自增列、byte[] 令牌列）
            if (IsPrimaryKey || IsIdentity || IsConcurrencyToken)
                return propertyValue;

            // 1. 列级存储格式开关（EnumAsString/IsJson，构建期已确保与 ConverterType 互斥）
            if (EnumAsString)
            {
                var enumType = UnderlyingType ?? PropertyType;

                // 枚举实例（常规写入、谓词枚举常量）直接走名称输出
                var enumValue = propertyValue as Enum;
                if (enumValue == null)
                {
                    // 字符串（弱类型集合经非泛型路径带入）按名称解析（忽略大小写），失败显式抛异常而非直通绑定（名称字符串与存储域比对永不命中）
                    if (propertyValue is string enumName)
                    {
                        try
                        {
                            enumValue = (Enum)Enum.Parse(enumType, enumName, ignoreCase: true);
                        }
                        catch (ArgumentException ex)
                        {
                            throw new ArgumentException($"值 '{enumName}' 不是枚举类型 '{enumType.Name}' 的有效成员名称，无法按名称解析。", ex);
                        }
                    }
                    else
                    {
                        // 整数（谓词常量经表达式编译器底层化）按枚举类型重建实例
                        enumValue = (Enum)Enum.ToObject(enumType, propertyValue);
                    }
                }

                return enumValue.ToString();
            }

            if (IsJson)
                return JsonColumnSerializer.Serialize(propertyValue, PropertyType);

            // 2. 转换器族（列级与全局可同时配置，列级优先）
            if (ConvertToFunc != null)
                return ConvertToFunc(propertyValue);

            // 全局转换器（可空列按底层类型匹配）
            var globalConverter = DbValueConverterRegistry.GetToDbValueConverter(UnderlyingType ?? PropertyType);
            if (globalConverter != null)
                return globalConverter(propertyValue);

            // 3. 标准类型对齐（兜底），对齐仅限无损形态，有损映射保持原值交存储层裁决
            return EntityValueConverter.ToDbValue(propertyValue, UnderlyingType ?? PropertyType);
        }

        #region 创建参数
        /// <summary>
        /// 将属性域值经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名以列名为基名经分配器分配。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="allocator">参数名分配器。</param>
        /// <param name="propertyValue">属性值。</param>
        public DbParameter CreateParameterForProperty(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object propertyValue)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), ConvertToDb(propertyValue));
        }

        /// <summary>
        /// 将属性域值经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名由调用方给定。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="parameterName">参数名。</param>
        /// <param name="propertyValue">属性值。</param>
        public DbParameter CreateParameterForProperty(IDbParameterBuilder parameterBuilder, string parameterName, object propertyValue)
        {
            return CreateParameterForDbValue(parameterBuilder, parameterName, ConvertToDb(propertyValue));
        }

        /// <summary>
        /// 从实体参数化本列，读属性值（<see cref="GetValue"/>）经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名以列名为基名经分配器分配。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="allocator">参数名分配器。</param>
        /// <param name="entity">实体实例。</param>
        public DbParameter CreateParameterForEntity(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object entity)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), GetValueForDb(entity));
        }

        /// <summary>
        /// 从实体参数化本列，读属性值（<see cref="GetValue"/>）经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名由调用方给定。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="parameterName">参数名。</param>
        /// <param name="entity">实体实例。</param>
        public DbParameter CreateParameterForEntity(IDbParameterBuilder parameterBuilder, string parameterName, object entity)
        {
            return CreateParameterForDbValue(parameterBuilder, parameterName, GetValueForDb(entity));
        }

        /// <summary>
        /// 将数据库域值直接参数化（跳过转换链，仅保留 DbType 判定），参数名以列名为基名经分配器分配。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="allocator">参数名分配器。</param>
        /// <param name="dbValue">数据库域值。</param>
        internal DbParameter CreateParameterForDbValue(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object dbValue)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), dbValue);
        }

        /// <summary>
        /// 将数据库域值直接参数化（跳过转换链，仅保留 DbType 判定），参数名由调用方给定。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="parameterName">参数名。</param>
        /// <param name="dbValue">数据库域值。</param>
        internal DbParameter CreateParameterForDbValue(IDbParameterBuilder parameterBuilder, string parameterName, object dbValue)
        {
            // 入参为转换链产物或框架托管列原样值；DbType 判定按绑定值运行时类型与列声明类型（可空列取底层类型）是否一致分流，
            // 一致沿用列 DbType，变形/域外值置 null 交提供程序按值推断（声明 DbType 描述存储列类型，须基于实际绑定值判定）
            var useDeclaredDbType = dbValue == null
                || dbValue is DBNull
                || dbValue.GetType() == (UnderlyingType ?? PropertyType);

            return parameterBuilder.CreateParameter(parameterName, dbValue, useDeclaredDbType ? DbType : null);
        }
        #endregion
    }
}
