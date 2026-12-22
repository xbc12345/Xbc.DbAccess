using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体属性与数据库列的映射单元，承载列配置与属性行为（编译读写委托、转换器链、自增 ID 回填）。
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
        /// 实际生效的 DBNull 处理策略。
        /// </summary>
        public DbNullHandling DbNullHandling { get; }

        /// <summary>
        /// 属性声明处的初始值，用于 <see cref="DbNullHandling.SkipAssignment"/> 的空值保持场景。
        /// </summary>
        public object InitialValue { get; }

        /// <summary>
        /// 数据库列类型。
        /// </summary>
        public DbType? DbType { get; }

        /// <summary>
        /// 属性值与数据库存储值之间的双向转换器类型。
        /// </summary>
        public Type ConverterType { get; }

        /// <summary>
        /// 自定义类型转换器实例。
        /// </summary>
        public object ConverterInstance { get; }

        /// <summary>
        /// 自定义类型转换器的读取转换方法（映射委托编译期经表达式树直调，写侧对应物为 <see cref="ConvertToFunc"/>）。
        /// </summary>
        public MethodInfo ConvertFromMethod { get; }

        /// <summary>
        /// 编译的转换器写入调用委托，替代反射 Invoke。
        /// </summary>
        public Func<object, object> ConvertToFunc { get; }

        /// <summary>
        /// 枚举列以名称字符串存储。
        /// </summary>
        public bool EnumAsString { get; }

        /// <summary>
        /// 列以 JSON 文本存储复杂类型属性。
        /// </summary>
        public bool IsJson { get; }

        /// <summary>
        /// 列的存储值是否经转换器变换（列级 <c>[Column(ConverterType)]</c> 或全局注册），此时存储值与属性值不同。
        /// </summary>
        public bool HasConverterTransform => ConverterType != null
            || DbValueConverterRegistry.GetToDbValueConverter(UnderlyingType ?? PropertyType) != null;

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
        /// 读取属性原值。
        /// </summary>
        public object GetValue(object entity)
        {
            return getValueFunc(entity);
        }

        /// <summary>
        /// 将原值直接设置到属性。
        /// </summary>
        public void SetValue(object entity, object value)
        {
            setValueFunc(entity, value);
        }

        /// <summary>
        /// 判断本列属性值是否为该列类型的默认值（int 的 0、int? 的 0 与 null、引用类型的 null 等）。
        /// </summary>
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
        /// 将自增 ID 回填到实体，数值类型间兼容转换后直接赋值，不走转换器链。
        /// </summary>
        public void BackfillIdentity(object entity, object initialValue)
        {
            // 取回失败显式抛出，避免 null 写入实体
            if (initialValue == null || initialValue == DBNull.Value)
                throw new InvalidOperationException($"自增列 '{ColumnName}' 的取回结果为空，无法回填自增 ID。");

            // 自增 ID 读取类型与属性类型可能不一致（如 SQLite 恒返回 Int64），数值间兼容转换后赋值
            if (!PropertyType.IsInstanceOfType(initialValue) && initialValue is IConvertible)
                initialValue = Convert.ChangeType(initialValue, UnderlyingType ?? PropertyType);

            setValueFunc(entity, initialValue);
        }

        /// <summary>
        /// 读取属性值并经 <see cref="ConvertToDb"/> 转换为数据库值。
        /// </summary>
        public object GetValueForDb(object entity)
        {
            var propertyValue = getValueFunc(entity);
            return ConvertToDb(propertyValue);
        }

        /// <summary>
        /// 将属性值转换为数据库值，主键/自增/并发令牌列原样返回（框架托管），非主键列依次应用列级存储开关、转换器（列级优先于全局注册）与标准类型对齐。
        /// </summary>
        internal object ConvertToDb(object propertyValue)
        {
            // null 统一转 DBNull
            if (propertyValue == null)
                return DBNull.Value;

            // 主键/自增/并发令牌列由框架直接读写，跳过转换链；构建期虽禁配列级转换器，全局注册仍可能按类型误命中
            if (IsPrimaryKey || IsIdentity || IsConcurrencyToken)
                return propertyValue;

            // 1. 列级存储格式开关（EnumAsString/IsJson，构建期已确保与 ConverterType 互斥）
            if (EnumAsString)
            {
                var enumType = UnderlyingType ?? PropertyType;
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
                            throw new ArgumentException($"值 '{enumName}' 不是枚举类型 '{enumType}' 的有效成员名称，无法按名称解析。", ex);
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
        public DbParameter CreateParameterForProperty(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object propertyValue)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), ConvertToDb(propertyValue));
        }

        /// <summary>
        /// 将属性域值经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名由调用方给定。
        /// </summary>
        public DbParameter CreateParameterForProperty(IDbParameterBuilder parameterBuilder, string parameterName, object propertyValue)
        {
            return CreateParameterForDbValue(parameterBuilder, parameterName, ConvertToDb(propertyValue));
        }

        /// <summary>
        /// 从实体参数化本列，读属性值（<see cref="GetValue"/>）经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名以列名为基名经分配器分配。
        /// </summary>
        public DbParameter CreateParameterForEntity(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object entity)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), GetValueForDb(entity));
        }

        /// <summary>
        /// 从实体参数化本列，读属性值（<see cref="GetValue"/>）经列转换链（<see cref="ConvertToDb"/>）转换后参数化，参数名由调用方给定。
        /// </summary>
        public DbParameter CreateParameterForEntity(IDbParameterBuilder parameterBuilder, string parameterName, object entity)
        {
            return CreateParameterForDbValue(parameterBuilder, parameterName, GetValueForDb(entity));
        }

        /// <summary>
        /// 将数据库域值直接参数化（不经转换链），参数名以列名为基名经分配器分配。
        /// </summary>
        internal DbParameter CreateParameterForDbValue(IDbParameterBuilder parameterBuilder, ParameterNameAllocator allocator, object dbValue)
        {
            return CreateParameterForDbValue(parameterBuilder, allocator.Allocate(ColumnName), dbValue);
        }

        /// <summary>
        /// 将数据库域值直接参数化（不经转换链），参数名由调用方给定。
        /// </summary>
        internal DbParameter CreateParameterForDbValue(IDbParameterBuilder parameterBuilder, string parameterName, object dbValue)
        {
            // DbType 判定按绑定值与列声明类型是否一致分流，一致沿用列 DbType，否则置 null 交提供程序推断
            var useDeclaredDbType = dbValue == null
                || dbValue is DBNull
                || dbValue.GetType() == (UnderlyingType ?? PropertyType);

            return parameterBuilder.CreateParameter(parameterName, dbValue, useDeclaredDbType ? DbType : null);
        }
        #endregion
    }
}
