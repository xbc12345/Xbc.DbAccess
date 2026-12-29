using System.Linq.Expressions;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列元数据构建器，校验声明配置并装配为不可变的实例。
    /// </summary>
    internal static class ColumnMetadataBuilder
    {
        // 基础列类型全集（无需转换器即可映射）
        private static readonly HashSet<Type> PrimitiveColumnTypes = new HashSet<Type>
        {
            typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
            typeof(int), typeof(uint), typeof(long), typeof(ulong),
            typeof(float), typeof(double), typeof(decimal),
            typeof(char), typeof(bool), typeof(string),
            typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan),
            typeof(Guid), typeof(byte[])
        };

        /// <summary>
        /// 校验声明配置并装配为不可变的列元数据实例（全部依赖在装配前备齐，出生即完整）。
        /// <para>主键/自增列/存储开关/转换器的约束统一快速失败；属性无映射手段且来源为隐式候选时返回 null。</para>
        /// </summary>
        /// <param name="entityType">实体类型，用于异常消息。</param>
        /// <param name="entityInstance">实体实例，用于读取属性初始值快照（null 时跳过）。</param>
        /// <param name="config">列的声明配置。</param>
        internal static ColumnMetadata Build(Type entityType, object entityInstance, ColumnMetadataConfig config)
        {
            var propertyType = config.PropertyInfo.PropertyType;
            var underlyingType = Nullable.GetUnderlyingType(propertyType);
            var effectiveType = underlyingType ?? propertyType;
            var propertyNameDisplay = $"{entityType}.{config.PropertyInfo.Name}";
            var propertyTypeDisplay = TypeHelper.GetDisplayName(propertyType);

            // 主键类型约束：不能为可空类型，且必须是有效主键类型
            if (config.IsPrimaryKey)
                ValidatePrimaryKeyType(propertyType, underlyingType, propertyNameDisplay, propertyTypeDisplay);

            // 自增列类型：不能为可空类型，且数据库自增仅支持 32/64 位整数
            if (config.IsIdentity)
                ValidateIdentityColumnType(propertyType, underlyingType, propertyNameDisplay, propertyTypeDisplay);

            // 列类型/映射手段校验：无映射手段的隐式候选列静默跳过
            if (ValidateColumnType(config, effectiveType, propertyNameDisplay))
                return null;

            // 列级开关的组合校验（互斥 + 单开关适用性）
            ValidateColumnStorageFlags(config, effectiveType, propertyNameDisplay, propertyTypeDisplay);

            // 初始值快照：未提供实体实例时跳过
            object initialValue = null;
            if (entityInstance != null)
            {
                try
                {
                    initialValue = config.PropertyInfo.GetValue(entityInstance);
                }
                catch (TargetInvocationException ex)
                {
                    throw new InvalidOperationException($"读取属性 '{config.PropertyInfo.DeclaringType}.{config.PropertyInfo.Name}' 的初始值时，属性 getter 抛出异常。", ex.InnerException ?? ex);
                }
            }

            // 解析 DBNull 实际生效策略（声明值在装配前解析，元数据出生即为生效值）
            var dbNullHandling = ResolveDbNullHandling(config.DbNullHandling, underlyingType, propertyType);

            // 创建列级转换器（无转换器列三值为 null）
            object converterInstance = null;
            MethodInfo convertFromMethod = null;
            Func<object, object> convertToFunc = null;
            if (config.ConverterType != null)
            {
                (converterInstance, convertFromMethod, convertToFunc) = CreateConverter(
                  config.ConverterType, propertyType, underlyingType, propertyNameDisplay, propertyTypeDisplay);
            }

            // 装配不可变元数据实例（全部依赖在构造前备齐）
            return new ColumnMetadata(
                config.PropertyInfo, underlyingType,
                config.ColumnName,
                config.IsPrimaryKey, config.IsIdentity, config.IsConcurrencyToken,
                dbNullHandling,
                initialValue,
                config.DbType,
                config.ConverterType, converterInstance, convertFromMethod, convertToFunc,
                config.EnumAsString, config.IsJson);
        }

        /// <summary>
        /// 校验主键列类型：不能为可空类型，且必须是有效主键类型，违反即抛出。
        /// </summary>
        private static void ValidatePrimaryKeyType(Type propertyType, Type underlyingType, string propertyNameDisplay, string propertyTypeDisplay)
        {
            if (underlyingType != null)
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 是主键列，不能为可空类型。");

            // 有效主键类型：32/64 位整数或 string/Guid
            if (propertyType != typeof(string) && propertyType != typeof(Guid)
                && propertyType != typeof(int) && propertyType != typeof(uint)
                && propertyType != typeof(long) && propertyType != typeof(ulong))
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 是主键列，其类型 '{propertyTypeDisplay}' 不是有效的主键类型。");
        }

        /// <summary>
        /// 校验自增列类型：不能为可空类型，且必须是 32/64 位整数，违反即抛出。
        /// </summary>
        private static void ValidateIdentityColumnType(Type propertyType, Type underlyingType, string propertyNameDisplay, string propertyTypeDisplay)
        {
            if (underlyingType != null)
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 是自增列，不能为可空类型。");

            // 数据库自增仅支持 32/64 位整数
            if (propertyType != typeof(int) && propertyType != typeof(uint)
                && propertyType != typeof(long) && propertyType != typeof(ulong))
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 是自增列，其类型 '{propertyTypeDisplay}' 不是有效的类型（仅支持 int/long/uint/ulong）。");
        }

        /// <summary>
        /// 校验非主键列的映射手段完整性：类型合法或有映射手段返回 false（继续装配）；
        /// 无任何映射手段时约定候选列（未标记 [Column]）返回 true 静默跳过，显式声明列抛出并指引映射手段。
        /// </summary>
        private static bool ValidateColumnType(ColumnMetadataConfig config, Type effectiveType, string propertyNameDisplay)
        {
            // 类型为基础列类型或枚举，或具备映射手段（JSON 存储、列级转换器、全局类型转换器）即为可装配
            if (PrimitiveColumnTypes.Contains(effectiveType) || effectiveType.IsEnum || HasColumnMappingMeans(config))
                return false;

            // 约定候选列（未标记 [Column]）静默跳过
            if (config.Source == ColumnMetadataConfigSource.Implicit)
                return true;

            // 显式声明（已标记 [Column]）但未配置任何映射手段，抛出异常
            throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 的类型不是基础类型，必须通过 [Column(IsJson = true)] 启用 JSON 存储或 [Column(ConverterType = ...)] 指定列级转换器，或注册全局类型转换器。");
        }

        /// <summary>
        /// 列是否具备基础类型之外的映射手段（JSON 存储、列级转换器或全局类型转换器）。
        /// </summary>
        private static bool HasColumnMappingMeans(ColumnMetadataConfig config)
        {
            return config.IsJson
                || config.ConverterType != null
                || DbValueConverterRegistry.GetToDbValueConverter(config.PropertyInfo.PropertyType) != null;
        }

        /// <summary>
        /// 校验列级开关（列角色/存储格式）的互斥与单开关适用性。
        /// </summary>
        private static void ValidateColumnStorageFlags(ColumnMetadataConfig config, Type effectiveType, string propertyNameDisplay, string propertyTypeDisplay)
        {
            var declaredFlags = new List<string>(5);
            if (config.IsIdentity)
                declaredFlags.Add("IsIdentity");

            if (config.IsConcurrencyToken)
                declaredFlags.Add("IsConcurrencyToken");

            if (config.EnumAsString)
                declaredFlags.Add("EnumAsString");

            if (config.IsJson)
                declaredFlags.Add("IsJson");

            if (config.ConverterType != null)
                declaredFlags.Add("ConverterType");

            // 任意组合均语义矛盾，统一报出全部冲突项
            if (declaredFlags.Count > 1)
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 同时声明了 {string.Join("、", declaredFlags)}，至多声明一个。");

            // 单开关的适用性校验（互斥已由上面的声明收集保证，分支内只管各自约束）
            if (config.IsConcurrencyToken)
            {
                // 令牌值由框架生成 Guid 字节，类型必须为 byte[]（映射 varbinary(16)/BLOB 等二进制列）
                if (config.PropertyInfo.PropertyType != typeof(byte[]))
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 是并发令牌列，其类型 '{propertyTypeDisplay}' 不是有效的类型（仅支持 byte[]）。");
            }
            else if (config.EnumAsString)
            {
                // EnumAsString 仅用于枚举类型列
                if (!effectiveType.IsEnum)
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 标记了 EnumAsString，但属性类型 '{propertyTypeDisplay}' 不是枚举类型。");
            }
            else if (config.IsJson)
            {
                // 值类型与 string/byte[] 均可直接映射列，无须标记 IsJson
                if (config.PropertyInfo.PropertyType.IsValueType || config.PropertyInfo.PropertyType == typeof(string) || config.PropertyInfo.PropertyType == typeof(byte[]))
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 标记了 IsJson，但属性类型 '{propertyTypeDisplay}' 可直接映射为数据库列，无须 JSON 存储（JSON 列仅限复杂引用类型）。");
            }
        }

        /// <summary>
        /// 解析实际 DBNull 处理策略。
        /// </summary>
        private static DbNullHandling ResolveDbNullHandling(DbNullHandling dbNullHandling, Type underlyingType, Type propertyType)
        {
            // 可空值类型或引用类型选择 SkipAssignment，否则为 ProviderException
            if (dbNullHandling == DbNullHandling.Default)
                return underlyingType != null || !propertyType.IsValueType
                    ? DbNullHandling.SkipAssignment
                    : DbNullHandling.ProviderException;

            // 其他策略原样返回
            return dbNullHandling;
        }

        /// <summary>
        /// 校验并创建列级转换器：无参构造检查、实例化（构造异常还原原始异常）、解析双向方法、编译写入委托。
        /// </summary>
        private static (object ConverterInstance, MethodInfo ConvertFromMethod, Func<object, object> ConvertToFunc) CreateConverter(
            Type converterType,
            Type propertyType,
            Type underlyingType,
            string propertyNameDisplay,
            string propertyTypeDisplay)
        {
            if (converterType.GetConstructor(Type.EmptyTypes) == null)
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 的转换器类型 '{converterType}' 未定义无参构造函数。");

            // 实例化转换器（构造执行异常还原原始异常并保留转换器类型上下文）
            object converterInstance;
            try
            {
                converterInstance = Activator.CreateInstance(converterType);
            }
            catch (TargetInvocationException ex)
            {
                throw new InvalidOperationException($"执行转换器类型 '{converterType}' 的无参构造函数时发生异常。", ex.InnerException ?? ex);
            }

            if (!TryResolveConverterMethods(converterType, propertyType, underlyingType, out var convertFromMethod, out var convertToMethod))
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 的转换器类型 '{converterType}' 未实现与属性类型匹配的 IDbValueConverter<{propertyTypeDisplay}> 接口。");

            // 写入侧编译委托替代反射 Invoke；读取侧 MethodInfo 经映射器表达式树直接引用，不需要在这里编译
            var convertToFunc = CompileConvertToDelegate(converterInstance, convertToMethod);
            return (converterInstance, convertFromMethod, convertToFunc);
        }

        /// <summary>
        /// 尝试解析转换器类型上与属性类型匹配的闭式 <see cref="IDbValueConverter{T}"/> 实现的双向转换方法。
        /// </summary>
        private static bool TryResolveConverterMethods(
            Type converterType,
            Type propertyType,
            Type underlyingType,
            out MethodInfo convertFromMethod,
            out MethodInfo convertToMethod)
        {
            convertFromMethod = null;
            convertToMethod = null;

            Type matchedInterface = null;
            foreach (var interfaceType in converterType.GetInterfaces())
            {
                if (!interfaceType.IsGenericType || interfaceType.GetGenericTypeDefinition() != typeof(IDbValueConverter<>))
                    continue;

                var argument = interfaceType.GetGenericArguments()[0];
                if (argument == propertyType)
                {
                    // 精确匹配至多一个（GetInterfaces 各闭式接口去重），命中即终止
                    matchedInterface = interfaceType;
                    break;
                }

                // 兼容匹配：记录后不终止，继续寻找精确形态（后者覆盖前者）
                if (underlyingType != null && argument == underlyingType)
                    matchedInterface = interfaceType;
            }

            if (matchedInterface == null)
                return false;

            convertFromMethod = matchedInterface.GetMethod("ConvertFrom");
            convertToMethod = matchedInterface.GetMethod("ConvertTo");
            return true;
        }

        /// <summary>
        /// 编译自定义转换器的写入调用委托，经构造函数固化到 <see cref="ColumnMetadata.ConvertToFunc"/>。
        /// </summary>
        private static Func<object, object> CompileConvertToDelegate(object converterInstance, MethodInfo convertToMethod)
        {
            // 把 ConvertTo 包成 Func<object, object>：入参 object 拆箱为形参类型、返回值装箱回 object
            // （以 Guid 转换器为例，即 value => (object)ConvertTo((Guid)value)）
            var valueParameter = Expression.Parameter(typeof(object), "value"); // 入参：object value

            // 调用接收者：converter 实例（转闭式接口类型）
            var callTarget = Expression.Convert(Expression.Constant(converterInstance), convertToMethod.DeclaringType);

            // 入参拆箱：(Guid)value
            var callArgument = Expression.Convert(valueParameter, convertToMethod.GetParameters()[0].ParameterType);

            // 调用 ConvertTo(value)，返回值装箱回 object
            var body = Expression.Convert(Expression.Call(callTarget, convertToMethod, callArgument), typeof(object));

            // 组装为 lambda 并编译成委托
            return Expression.Lambda<Func<object, object>>(body, valueParameter).Compile();
        }
    }
}
