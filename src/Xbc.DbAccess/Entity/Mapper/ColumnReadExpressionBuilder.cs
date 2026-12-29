using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列值读取表达式构建器，实体赋值与投影读取共用的读取侧构建层，按列配置优先级分派读取策略并构建表达式树片段。
    /// </summary>
    internal static class ColumnReadExpressionBuilder
    {
        private static readonly MethodInfo DbDataReader_IsDBNullMethod = typeof(DbDataReader)
            .GetMethod(nameof(DbDataReader.IsDBNull), new[] { typeof(int) });

        private static readonly MethodInfo DbDataReader_GetStringMethod = typeof(DbDataReader)
            .GetMethod(nameof(DbDataReader.GetString), new[] { typeof(int) });

        private static readonly MethodInfo DbDataReader_GetValueMethod = typeof(DbDataReader)
            .GetMethod(nameof(DbDataReader.GetValue), new[] { typeof(int) });

        /// <summary>
        /// .NET 类型到 DbDataReader 读取方法的映射，按属性类型选择 getter 构建 direct read 表达式。
        /// </summary>
        private static readonly Dictionary<Type, MethodInfo> GetterMethods = new Dictionary<Type, MethodInfo>
        {
            [typeof(string)] = DbDataReader_GetStringMethod,
            [typeof(bool)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetBoolean), new[] { typeof(int) }),
            [typeof(int)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetInt32), new[] { typeof(int) }),
            [typeof(long)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetInt64), new[] { typeof(int) }),
            [typeof(short)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetInt16), new[] { typeof(int) }),
            [typeof(byte)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetByte), new[] { typeof(int) }),
            [typeof(DateTime)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetDateTime), new[] { typeof(int) }),
            [typeof(decimal)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetDecimal), new[] { typeof(int) }),
            [typeof(double)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetDouble), new[] { typeof(int) }),
            [typeof(float)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetFloat), new[] { typeof(int) }),
            [typeof(Guid)] = typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetGuid), new[] { typeof(int) }),
            [typeof(byte[])] = DbDataReader_GetValueMethod,
        };

        // Enum.Parse<TEnum>(string, bool) 泛型定义缓存，EnumAsString 列解析用；须精确匹配 string/bool 版本（.NET 8 有同参数数的 ReadOnlySpan 重载）
        private static readonly MethodInfo Enum_ParseGenericMethod = typeof(Enum)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == nameof(Enum.Parse) && m.IsGenericMethodDefinition
                && m.GetParameters().Length == 2
                && m.GetParameters()[0].ParameterType == typeof(string)
                && m.GetParameters()[1].ParameterType == typeof(bool));

        // JsonColumnSerializer.Deserialize 静态方法缓存，用于 JSON 列读取的表达式树构建
        private static readonly MethodInfo JsonColumnSerializer_DeserializeMethod = typeof(JsonColumnSerializer)
            .GetMethod(nameof(JsonColumnSerializer.Deserialize), new[] { typeof(string), typeof(Type) });

        // DbValueConvert.ChangeType 静态方法缓存，表达式树兜底直连纯标量转换引擎（数值族有损守卫已由编译期快路径 ConvertLossless 承担）
        private static readonly MethodInfo DbValueConvert_ChangeTypeMethod = typeof(DbValueConvert)
            .GetMethod(nameof(DbValueConvert.ChangeType), new[] { typeof(object), typeof(Type) });

        // Func<object, object>.Invoke 方法缓存，用于全局转换器委托调用的表达式树构建
        private static readonly MethodInfo FuncObjectObject_InvokeMethod = typeof(Func<object, object>)
            .GetMethod("Invoke", new[] { typeof(object) });

        // 行内守卫方法 ConvertLossless 缓存，构建期按（字段类型，属性基础类型）实例化强类型行内守卫调用编进委托，行内无装箱
        private static readonly MethodInfo ConvertLosslessMethod = typeof(ColumnReadExpressionBuilder)
            .GetMethod(nameof(ConvertLossless), BindingFlags.NonPublic | BindingFlags.Static);

        // InvalidCastException 字符串构造函数缓存，用于 DBNull 抛异常模式下的表达式树构建
        private static readonly ConstructorInfo InvalidCastExceptionConstructor = typeof(InvalidCastException)
            .GetConstructor(new[] { typeof(string) });

        /// <summary>
        /// 创建 IsDBNull 检查调用表达式，生成：reader.IsDBNull(columnIndex)。
        /// </summary>
        internal static MethodCallExpression CreateIsDbNullCheck(ParameterExpression readerParam, int columnIndex)
        {
            return Expression.Call(readerParam, DbDataReader_IsDBNullMethod, Expression.Constant(columnIndex));
        }

        /// <summary>
        /// 创建 GetString 调用表达式（string/EnumAsString/IsJson 等文本读取通道共用），生成：reader.GetString(columnIndex)。
        /// </summary>
        internal static MethodCallExpression CreateGetStringCall(ParameterExpression readerParam, int columnIndex)
        {
            return Expression.Call(readerParam, DbDataReader_GetStringMethod, Expression.Constant(columnIndex));
        }

        /// <summary>
        /// 创建 GetValue 调用表达式（byte[]/转换器列等无强类型读取方法的读取通道共用），生成：reader.GetValue(columnIndex)。
        /// </summary>
        internal static MethodCallExpression CreateGetValueCall(ParameterExpression readerParam, int columnIndex)
        {
            return Expression.Call(readerParam, DbDataReader_GetValueMethod, Expression.Constant(columnIndex));
        }

        /// <summary>
        /// 创建 DbValueConvert.ChangeType 调用表达式（通用转换兜底与聚合无元数据读取共用），生成：DbValueConvert.ChangeType(value, targetType)。
        /// </summary>
        internal static MethodCallExpression CreateChangeTypeCall(Expression valueExpression, Type targetType)
        {
            return Expression.Call(DbValueConvert_ChangeTypeMethod, valueExpression, Expression.Constant(targetType));
        }

        /// <summary>
        /// 创建抛出 InvalidCastException 异常的表达式，用于 DbNullHandling.ThrowException 策略。
        /// </summary>
        internal static UnaryExpression CreateThrowInvalidCastExceptionExpression(string propertyName, Type resultType = null)
        {
            // 最终生成（C# 伪代码）：throw new InvalidCastException("属性...")
            var constantExpr = Expression.Constant($"属性 '{propertyName}' 配置了 [Column(DbNullHandling = DbNullHandling.ThrowException)]，无法接受数据库中的 NULL 值。");
            var newExceptionExpr = Expression.New(InvalidCastExceptionConstructor, constantExpr);
            return resultType == null
                ? Expression.Throw(newExceptionExpr)
                : Expression.Throw(newExceptionExpr, resultType);
        }

        /// <summary>
        /// 创建列值读取表达式，策略分派入口，按优先级依次判定：EnumAsString → JSON → 列级转换器 → 全局转换器 → 取值（强类型直读或通用转换兜底）。
        /// </summary>
        internal static Expression CreateColumnReadExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata, Type fieldType)
        {
            // 1.EnumAsString 列，与写侧「枚举实例 → 名称字符串」对称
            if (columnMetadata.EnumAsString)
                return CreateEnumParseReadExpression(readerParam, columnIndex, columnMetadata);

            // 2.JSON 列，数据库文本反序列化为属性类型
            if (columnMetadata.IsJson)
                return CreateJsonDeserializeExpression(readerParam, columnIndex, columnMetadata);

            // 3.自定义类型转换器
            if (columnMetadata.ConverterType != null)
                return CreateColumnConverterExpression(readerParam, columnIndex, columnMetadata);

            // 4.全局转换器查表（角色列排除）：主键/自增/并发令牌列的值由框架直接读写，避免按类型注册的全局转换器误命中（byte[] 令牌列、整数自增列）
            var globalConverter = columnMetadata.IsPrimaryKey || columnMetadata.IsIdentity || columnMetadata.IsConcurrencyToken
                ? null
                : DbValueConverterRegistry.GetFromDbValueConverter(columnMetadata.PropertyType);
            if (globalConverter != null)
                return CreateGlobalConverterExpression(readerParam, columnIndex, columnMetadata, globalConverter);

            // 5、6.取值（强类型直读和通用转换兜底）
            return CreateValueReadExpression(readerParam, columnIndex, fieldType, columnMetadata.PropertyType);
        }

        /// <summary>
        /// 创建取值表达式（策略 5、6），生成：reader.GetInt32(columnIndex) 或 DbValueConvert.ChangeType(reader.GetValue(columnIndex), typeof(TProperty))；
        /// 字段类型可直读时按其选 getter 并包回声明类型，否则使用 GetValue 经 DbValueConvert.ChangeType 兜底。
        /// </summary>
        internal static Expression CreateValueReadExpression(ParameterExpression readerParam, int columnIndex, Type fieldType, Type propertyType)
        {
            // 强类型直读：字段类型可直读时按其选 getter 并包回声明类型
            var readExpr = CreateDirectReadExpression(readerParam, columnIndex, fieldType, propertyType);
            if (readExpr != null)
                return readExpr;

            // 通用转换兜底：跨族不一致与表外类型的唯一路径
            return CreateDbValueConvertExpression(readerParam, columnIndex, propertyType);
        }

        /// <summary>
        /// 创建 [Column(EnumAsString = true)] 列的读取表达式，生成：(TProperty)Enum.Parse&lt;TEnum&gt;(reader.GetString(columnIndex), true)。
        /// <para>与写侧「枚举实例 → 名称字符串」对称，Enum.Parse 忽略大小写；数字字符串（如 "1"）按数值解析，与通用兜底链的处理一致。</para>
        /// </summary>
        private static UnaryExpression CreateEnumParseReadExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata)
        {
            var propertyType = columnMetadata.PropertyType;
            var effectiveType = columnMetadata.UnderlyingType ?? propertyType;

            // 读取名称字符串，生成：reader.GetString(columnIndex)
            var getStringCall = CreateGetStringCall(readerParam, columnIndex);

            // 解析枚举，生成：Enum.Parse<TEnum>(getStringCall, true)
            var enumParseCall = Expression.Call(
                Enum_ParseGenericMethod.MakeGenericMethod(effectiveType),
                getStringCall,
                Expression.Constant(true));

            // 最终生成（C# 伪代码）：(TProperty)Enum.Parse<TEnum>(reader.GetString(columnIndex), true)
            return Expression.Convert(enumParseCall, propertyType);
        }

        /// <summary>
        /// 创建 [Column(IsJson = true)] 列的读取表达式，生成：(TProperty)JsonColumnSerializer.Deserialize(reader.GetString(columnIndex), typeof(TProperty))。
        /// </summary>
        private static UnaryExpression CreateJsonDeserializeExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata)
        {
            var propertyType = columnMetadata.PropertyType;

            // 读取 JSON 文本，生成：reader.GetString(columnIndex)
            var getStringCall = CreateGetStringCall(readerParam, columnIndex);

            // 反序列化，生成：JsonColumnSerializer.Deserialize(getStringCall, typeof(TProperty))
            var deserializeCall = Expression.Call(
                JsonColumnSerializer_DeserializeMethod,
                getStringCall,
                Expression.Constant(propertyType));

            // 最终生成（C# 伪代码）：(TProperty)JsonColumnSerializer.Deserialize(reader.GetString(columnIndex), typeof(TProperty))
            return Expression.Convert(deserializeCall, propertyType);
        }

        /// <summary>
        /// 创建列级转换器（[Column(ConverterType = typeof(TConverter))]）的读取表达式，生成：(TProperty)converter.ConvertFrom(reader.GetValue(columnIndex))。
        /// <para>读取方式为 GetValue，存储域类型对转换器实现不可知（使用转换器的固有代价）。</para>
        /// </summary>
        private static UnaryExpression CreateColumnConverterExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata)
        {
            var propertyType = columnMetadata.PropertyType;

            // 转换器实例（构建元数据时创建的无状态单例，与写路径 ConvertToDb 共用同一实例）
            var converterInstance = Expression.Constant(columnMetadata.ConverterInstance);

            // 读取值，生成：reader.GetValue(columnIndex)
            var getValueCall = CreateGetValueCall(readerParam, columnIndex);

            // 调用转换器，生成：converter.ConvertFrom(reader.GetValue(columnIndex))
            var convertFromCall = Expression.Call(
                converterInstance,
                columnMetadata.ConvertFromMethod,
                getValueCall);

            // 最终生成（C# 伪代码）：(TProperty)converter.ConvertFrom(reader.GetValue(columnIndex))
            return Expression.Convert(convertFromCall, propertyType);
        }

        /// <summary>
        /// 创建全局转换器（DbValueConverterRegistry）的读取表达式，生成：(TProperty)globalConverter(reader.GetValue(columnIndex))。
        /// <para>转换器委托构建时查表固化，注册表冻结语义保证固化分支在进程生命周期内不再变化。</para>
        /// </summary>
        private static UnaryExpression CreateGlobalConverterExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata, Func<object, object> globalConverter)
        {
            var propertyType = columnMetadata.PropertyType;

            // 读取值，生成：reader.GetValue(columnIndex)
            var getValueCall = CreateGetValueCall(readerParam, columnIndex);

            // 委托常量调用 Invoke，生成：globalConverter.Invoke(reader.GetValue(columnIndex))
            var convertFromCall = Expression.Call(
                Expression.Constant(globalConverter),
                FuncObjectObject_InvokeMethod,
                getValueCall);

            // 最终生成（C# 伪代码）：(TProperty)globalConverter.Invoke(reader.GetValue(columnIndex))
            return Expression.Convert(convertFromCall, propertyType);
        }

        /// <summary>
        /// 创建强类型直读表达式，生成：reader.GetInt32(columnIndex)，可空声明类型经 Expression.Convert 包成 Nullable；不可直读返回 null。
        /// </summary>
        private static Expression CreateDirectReadExpression(ParameterExpression readerParam, int columnIndex, Type fieldType, Type propertyType)
        {
            var effectiveType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
            Expression readExpr;

            if (fieldType == effectiveType)
            {
                // 无专用 getter（如 DateTimeOffset 表外类型）返回 null，交由上层走通用转换兜底
                if (!GetterMethods.TryGetValue(fieldType, out var getterMethod))
                    return null;

                readExpr = Expression.Call(readerParam, getterMethod, Expression.Constant(columnIndex));
            }
            else if (TypeHelper.IsNumeric(fieldType, includeNullable: false)
                && TypeHelper.IsNumeric(effectiveType, includeNullable: false))
            {
                // 数值族跨型：按字段类型选 getter 再转换到属性基础类型，无 getter 返回 null 交由上层走通用转换兜底
                if (!GetterMethods.TryGetValue(fieldType, out var numericGetter))
                    return null;

                var numericGetterCall = Expression.Call(readerParam, numericGetter, Expression.Constant(columnIndex));
                readExpr = CreateNumericConversionExpression(numericGetterCall, effectiveType);
            }
            else
            {
                return null;
            }

            // byte[] 的 getter 是 GetValue（返回 object，GetterMethods 表唯一读取类型与键不一致的条目），统一按读取类型对齐声明类型
            return readExpr.Type == propertyType
                ? readExpr
                : Expression.Convert(readExpr, propertyType);
        }

        /// <summary>
        /// 创建数值转换表达式，将 getter 读取值转换到属性基础类型。
        /// <para>构建期按无损性分流：无损宽化直接生成转换形态（伪代码：int → long 为 (long)reader.GetInt32(columnIndex)，零开销）；
        /// 有损风险方向（小数源到整数目标、整数窄化）生成行内守卫调用（伪代码：ConvertLossless&lt;decimal, long&gt;(reader.GetDecimal(columnIndex))）。</para>
        /// </summary>
        private static Expression CreateNumericConversionExpression(Expression getMethodCall, Type effectiveType)
        {
            var sourceIsInteger = TypeHelper.IsInteger(getMethodCall.Type, includeNullable: false);
            var targetIsInteger = TypeHelper.IsInteger(effectiveType, includeNullable: false);

            // 浮点/decimal 目标：直接转换，最坏丢精度或显式抛异常，不产生静默错值
            if (!targetIsInteger)
                return Expression.Convert(getMethodCall, effectiveType);

            // 整数目标：装得下（无损宽化，如 int → long）直接转换
            if (sourceIsInteger && TypeHelper.IsLosslessIntegralWidening(getMethodCall.Type, effectiveType))
                return Expression.Convert(getMethodCall, effectiveType);

            // 无损性取决于运行时值而非类型组合（窄化值可能恰好装得下、小数源可能是整数值），行内守卫逐行判定：无损转换，有损报错
            var method = ConvertLosslessMethod.MakeGenericMethod(getMethodCall.Type, effectiveType);
            return Expression.Call(method, getMethodCall);
        }

        /// <summary>
        /// 无损守卫转换数值读取值，无损时直接转换，小数部分非零或超出目标范围抛 InvalidOperationException。
        /// </summary>
        /// <typeparam name="TSource">字段读取类型（getter 返回类型）。</typeparam>
        /// <typeparam name="TTarget">属性基础类型（构建期分流保证为整数族）。</typeparam>
        private static TTarget ConvertLossless<TSource, TTarget>(TSource value)
            where TSource : struct
            where TTarget : struct
        {
            // 小数源 → 整数目标（构建期分流保证整数目标才走守卫）：小数部分非零即有损
            if (TypeHelper.HasNonZeroFraction(value))
                throw new InvalidOperationException($"数据库值 '{value}'（{typeof(TSource)}）带非零小数部分，超出目标类型 '{typeof(TTarget)}' 的可表示范围。");

            try
            {
                return (TTarget)Convert.ChangeType(value, typeof(TTarget));
            }
            catch (OverflowException ex)
            {
                throw new InvalidOperationException($"数据库值 '{value}'（{typeof(TSource)}）超出目标类型 '{typeof(TTarget)}' 的可表示范围。", ex);
            }
        }

        /// <summary>
        /// 创建通用转换兜底读取表达式，生成：(TProperty)DbValueConvert.ChangeType(reader.GetValue(columnIndex), typeof(TProperty))。
        /// <para>到达场景：表外类型（枚举、DateTimeOffset、TimeSpan 等无专用 getter 的类型，含字段侧的 uint/ulong 等无符号族）；
        /// 跨族组合（字段类型与属性类型不一致且不属同一数值族）。</para>
        /// </summary>
        private static UnaryExpression CreateDbValueConvertExpression(ParameterExpression readerParam, int columnIndex, Type propertyType)
        {
            // 读取值，生成：reader.GetValue(columnIndex)
            var getValueCall = CreateGetValueCall(readerParam, columnIndex);

            // 调用 ChangeType(value, targetType)
            var convertCall = CreateChangeTypeCall(getValueCall, propertyType);

            // 最终生成（C# 伪代码）：(TProperty)DbValueConvert.ChangeType(reader.GetValue(columnIndex), typeof(TProperty))
            return Expression.Convert(convertCall, propertyType);
        }
    }
}
