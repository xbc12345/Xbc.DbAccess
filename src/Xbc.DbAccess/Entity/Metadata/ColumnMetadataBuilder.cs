using System.Linq.Expressions;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列元数据构建器，校验声明配置并装配不可变的列元数据实例（声明来源无关：特性解析经 <see cref="ColumnAttributeResolver"/>）。
    /// </summary>
    internal static class ColumnMetadataBuilder
    {
        /// <summary>
        /// 校验声明配置并装配不可变的列元数据实例（全部依赖在装配前备齐，出生即完整）。
        /// <para>主键/自增列/存储开关/转换器的约束统一在此快速失败；来源为可选配置且属性无映射手段时返回 null 不装配。</para>
        /// </summary>
        /// <param name="entityType">实体类型，用于异常消息。</param>
        /// <param name="config">列的声明配置。</param>
        /// <param name="entityInstance">实体实例，用于读取属性初始值快照（null 时跳过，如测试等轻量装配场景）。</param>
        internal static ColumnMetadata Build(Type entityType, ColumnMetadataConfig config, object entityInstance)
        {
            // 获取属性底层类型（处理可空类型），生效类型为全局转换器匹配与开关适用性的判定基准
            var propertyType = config.PropertyInfo.PropertyType;
            var underlyingType = Nullable.GetUnderlyingType(propertyType);
            var effectiveType = underlyingType ?? propertyType;
            var propertyNameDisplay = $"{entityType}.{config.PropertyInfo.Name}";
            var propertyTypeDisplay = TypeHelper.GetDisplayName(propertyType);

            // 主键类型约束：不能为可空类型，且必须是有效主键类型（不支持枚举）
            if (config.IsPrimaryKey)
            {
                if (underlyingType != null)
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 是主键列，不能为可空类型。");

                if (!IsValidPrimaryKeyType(propertyType))
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 是主键列，其类型 '{propertyTypeDisplay}' 不是有效的主键类型。");
            }
            else if (!IsValidColumnType(effectiveType)
                && config.ConverterType == null
                && !config.IsJson
                && DbValueConverterRegistry.GetToDbValueConverter(effectiveType) == null)
            {
                // 约定候选列（未标记 [Column]）静默跳过
                if (config.Source == ColumnConfigSource.Implicit)
                    return null;

                // 显式声明（已标记 [Column]）但未配置任何映射手段，抛出异常
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 的类型不是基础类型，必须通过 [Column(ConverterType = ...)] 指定列级转换器、[Column(IsJson = true)] 启用 JSON 存储，或注册全局类型转换器。");
            }

            // 自增列类型：数据库自增仅支持 32/64 位整数，其他整数类型范围太小不适合做自增列
            if (config.IsIdentity && !IsValidIdentityColumnType(propertyType))
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 是自增列，其类型 '{propertyTypeDisplay}' 不是有效的类型（仅支持 int/long/uint/ulong）。");

            // 列级开关的组合校验（互斥 + 单开关适用性：并发令牌/枚举字符串/JSON）
            ValidateColumnStorageFlags(config, effectiveType, propertyNameDisplay, propertyTypeDisplay);

            // 初始值快照（SkipAssignment 判定的比较基准）：未提供实体实例时跳过（元数据 InitialValue 保持 null）
            object initialValue = null;
            if (entityInstance != null)
            {
                try
                {
                    initialValue = config.PropertyInfo.GetValue(entityInstance);
                }
                catch (TargetInvocationException ex)
                {
                    throw new InvalidOperationException($"读取属性 '{config.PropertyInfo.DeclaringType}.{config.PropertyInfo.Name}' 的初始值时，属性 getter 抛出异常（初始值用于值未变跳过赋值的判定基准），请检查属性初始化器实现。", ex.InnerException ?? ex);
                }
            }

            // 解析 DBNull 实际生效策略（声明值在装配前解析，元数据出生即为生效值）
            var dbNullHandling = ResolveDbNullHandling(config.DbNullHandling, underlyingType, propertyType);

            // 校验并创建转换器（快速失败：无参构造函数存在性与闭式接口匹配；实例化、双向方法解析与写入委托编译就地完成，读写路径共用同一实例）
            MethodInfo convertFromMethod = null;
            MethodInfo convertToMethod = null;
            object converterInstance = null;
            Func<object, object> convertToFunc = null;

            if (config.ConverterType != null)
            {
                if (config.ConverterType.GetConstructor(Type.EmptyTypes) == null)
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 的转换器类型 '{config.ConverterType}' 未定义无参构造函数。");

                // 实例化转换器（构造执行异常还原原始异常并保留转换器类型上下文）
                try
                {
                    converterInstance = Activator.CreateInstance(config.ConverterType);
                }
                catch (TargetInvocationException ex)
                {
                    throw new InvalidOperationException($"执行转换器类型 '{config.ConverterType}' 的无参构造函数时发生异常，请检查构造函数实现。", ex.InnerException ?? ex);
                }

                if (!TryResolveConverterMethods(config.ConverterType, propertyType, out convertFromMethod, out convertToMethod))
                    throw new InvalidOperationException(
                        $"属性 '{propertyNameDisplay}' 的转换器类型 '{config.ConverterType}' 未实现 IDbValueConverter<{propertyTypeDisplay}> 接口，" +
                        "[Column(ConverterType)] 要求转换器实现与属性类型匹配的 IDbValueConverter<T>（可空属性兼容 T 为基础类型）。");

                // 编译转换器写入调用委托，替代反射 Invoke
                convertToFunc = CompileConvertToDelegate(converterInstance, convertToMethod);
            }

            // 装配不可变元数据实例（全部依赖在构造前备齐）
            return new ColumnMetadata(
                config.PropertyInfo,
                underlyingType,
                config.ColumnName,
                config.IsPrimaryKey,
                config.IsIdentity,
                config.IsConcurrencyToken,
                dbNullHandling,
                initialValue,
                config.DbType,
                config.ConverterType,
                converterInstance,
                convertFromMethod,
                convertToFunc,
                config.EnumAsString,
                config.IsJson);
        }

        /// <summary>
        /// 检查类型是否为有效的主键类型（32/64 位整数或 string/Guid）。
        /// </summary>
        internal static bool IsValidPrimaryKeyType(Type type)
        {
            // uint/ulong 适合 MySQL 等原生支持无符号整型的提供程序；
            // SqlClient/Oracle 不支持 UInt 系列参数映射，首次执行时抛提供程序异常，此时请改用 int/long 主键（保持宽松，由提供程序侧决定是否可用）
            var primaryKeyTypes = new HashSet<Type>
            {
                typeof(string), typeof(Guid), typeof(int), typeof(uint), typeof(long), typeof(ulong)
            };
            return primaryKeyTypes.Contains(type);
        }

        /// <summary>
        /// 检查类型是否为有效的自增列类型（数据库自增仅支持 32/64 位整数）。
        /// </summary>
        private static bool IsValidIdentityColumnType(Type type)
        {
            var identityColumnTypes = new HashSet<Type> { typeof(int), typeof(uint), typeof(long), typeof(ulong) };
            return identityColumnTypes.Contains(type);
        }

        /// <summary>
        /// 检查类型是否为有效的列类型（基础类型或枚举，无需转换器即可映射）。
        /// </summary>
        internal static bool IsValidColumnType(Type type)
        {
            var primitiveTypes = new HashSet<Type>
            {
                // 整数类型
                typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
                typeof(int), typeof(uint), typeof(long), typeof(ulong),
                // 浮点类型
                typeof(float), typeof(double),
                // 其他基础类型
                typeof(char), typeof(bool),
                // 字符串
                typeof(string),
                // 日期时间相关类型
                typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan),
                // Guid
                typeof(Guid),
                // decimal
                typeof(decimal),
                // 字节数组（对应数据库的 varbinary/blob 类型）
                typeof(byte[])
            };
            return primitiveTypes.Contains(type) || type.IsEnum;
        }

        /// <summary>
        /// 校验列级开关（列角色/存储格式）的互斥与单开关适用性。
        /// </summary>
        /// <param name="config">列的声明配置。</param>
        /// <param name="effectiveType">属性的生效类型（可空类型取基础类型）。</param>
        /// <param name="propertyNameDisplay">属性显示名，用于异常消息。</param>
        /// <param name="propertyTypeDisplay">属性类型显示名，用于异常消息。</param>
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
                throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 同时声明了 {string.Join("、", declaredFlags)}，列级开关至多其一。");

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
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 标记了 EnumAsString，但属性类型 '{propertyTypeDisplay}' 不是枚举类型（可空枚举按基础枚举校验）。");
            }
            else if (config.IsJson)
            {
                // 值类型本可直接映射列，标记 IsJson 属误配
                if (config.PropertyInfo.PropertyType.IsValueType)
                    throw new InvalidOperationException($"属性 '{propertyNameDisplay}' 标记了 IsJson，但属性类型 '{propertyTypeDisplay}' 是值类型，JSON 列属性必须是引用类型（复杂类型/集合）。");

                // string/byte[] 可直接映射列：误标会改变列存储形态（引号包裹/base64 编码），且禁用该列的文本匹配与排序能力，构建期显式拦截
                if (config.PropertyInfo.PropertyType == typeof(string) || config.PropertyInfo.PropertyType == typeof(byte[]))
                    throw new InvalidOperationException(
                        $"属性 '{propertyNameDisplay}' 标记了 IsJson，但属性类型 '{propertyTypeDisplay}' 可直接映射为数据库列，无需 JSON 序列化；" +
                        "误标会改变列存储形态（引号包裹/base64 编码）并禁用文本匹配与排序等能力。");
            }
        }

        /// <summary>
        /// 解析实际 DBNull 处理策略。
        /// </summary>
        private static DbNullHandling ResolveDbNullHandling(DbNullHandling dbNullHandling, Type underlyingType, Type propertyType)
        {
            // 能持有 null：可空值类型（UnderlyingType 非 null）或引用类型
            //（引用类型无运行时可空标记，NRT 标注仅编译器层，一律视为可空，数据库 NULL 装进引用属性完全合法）
            var canHoldNull = underlyingType != null || !propertyType.IsValueType;

            // Default：按属性类型自动选择；非可空值类型直接读取不检查 NULL（对齐 Dapper/EF Core），
            // 需要 NULL 保持初始值的列应显式声明 SkipAssignment
            if (dbNullHandling == DbNullHandling.Default)
                return canHoldNull ? DbNullHandling.SkipAssignment : DbNullHandling.ProviderException;

            // ProviderException 遇能持有 null 的属性退化为 SkipAssignment（NULL 是其合法值，不能跳过检查）
            if (dbNullHandling == DbNullHandling.ProviderException && canHoldNull)
                return DbNullHandling.SkipAssignment;

            return dbNullHandling;
        }

        /// <summary>
        /// 尝试解析转换器类型上与属性类型匹配的闭式 <see cref="IDbValueConverter{T}"/> 实现（含基类实现的接口）的双向转换方法。
        /// </summary>
        /// <param name="converterType">转换器类型。</param>
        /// <param name="propertyType">属性类型，接口泛型实参的匹配目标。</param>
        /// <param name="convertFromMethod">解析出的读取转换方法。</param>
        /// <param name="convertToMethod">解析出的写入转换方法。</param>
        private static bool TryResolveConverterMethods(Type converterType, Type propertyType, out MethodInfo convertFromMethod, out MethodInfo convertToMethod)
        {
            convertFromMethod = null;
            convertToMethod = null;

            var underlyingType = Nullable.GetUnderlyingType(propertyType);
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

            // 解析闭式接口方法（签名由接口约定保证：ConvertFrom(object) 返回 T、ConvertTo(T) 返回 object）
            convertFromMethod = matchedInterface.GetMethod("ConvertFrom");
            convertToMethod = matchedInterface.GetMethod("ConvertTo");
            return true;
        }

        /// <summary>
        /// 编译自定义转换器的写入调用委托，经构造函数固化到元数据的 ConvertToFunc。
        /// </summary>
        /// <param name="converterInstance">转换器实例。</param>
        /// <param name="convertToMethod">写入转换方法。</param>
        private static Func<object, object> CompileConvertToDelegate(object converterInstance, MethodInfo convertToMethod)
        {
            // 等价于 value => (object)converterInstance.ConvertTo((TParam)value)
            var valueParameter = Expression.Parameter(typeof(object), "value");
            var callTarget = Expression.Convert(Expression.Constant(converterInstance), convertToMethod.DeclaringType);
            var callArgument = Expression.Convert(valueParameter, convertToMethod.GetParameters()[0].ParameterType);
            var body = Expression.Convert(Expression.Call(callTarget, convertToMethod, callArgument), typeof(object));
            return Expression.Lambda<Func<object, object>>(body, valueParameter).Compile();
        }
    }
}
