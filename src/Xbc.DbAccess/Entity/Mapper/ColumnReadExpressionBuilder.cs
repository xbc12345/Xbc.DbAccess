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
        // DbDataReader 基础读取方法（非按类型分派，命名调用点的构建用）；静态字段按声明顺序初始化，须先于引用它们的 GetterMethods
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
            [typeof(byte[])] = DbDataReader_GetValueMethod,// 无专用 getter，GetValue + 引用强转（二进制列跨提供程序恒返回 byte[]）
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

        // EntityValueConverter.FromDbValue 静态方法缓存，通用转换兜底读取表达式的构建用
        private static readonly MethodInfo EntityValueConverter_FromDbValueMethod = typeof(EntityValueConverter)
            .GetMethod(nameof(EntityValueConverter.FromDbValue), new[] { typeof(object), typeof(Type) });

        // Func<object, object>.Invoke 方法缓存，用于全局转换器委托调用的表达式树构建
        private static readonly MethodInfo FuncObjectObject_InvokeMethod = typeof(Func<object, object>)
            .GetMethod("Invoke", new[] { typeof(object) });

        // 行内守卫方法 ConvertOrThrow 缓存，构建期按（字段类型，属性基础类型）实例化强类型行内守卫调用编进委托，行内无装箱
        private static readonly MethodInfo ConvertOrThrowMethod = typeof(ColumnReadExpressionBuilder)
            .GetMethod(nameof(ConvertOrThrow), BindingFlags.NonPublic | BindingFlags.Static);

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
        /// 创建 GetString 调用表达式（EnumAsString/JSON 等文本读取通道共用），生成：reader.GetString(columnIndex)。
        /// </summary>
        internal static MethodCallExpression CreateGetStringCall(ParameterExpression readerParam, int columnIndex)
        {
            return Expression.Call(readerParam, DbDataReader_GetStringMethod, Expression.Constant(columnIndex));
        }

        /// <summary>
        /// 创建 GetValue 调用表达式（无强类型读取方法的读取通道共用），生成：reader.GetValue(columnIndex)。
        /// </summary>
        internal static MethodCallExpression CreateGetValueCall(ParameterExpression readerParam, int columnIndex)
        {
            return Expression.Call(readerParam, DbDataReader_GetValueMethod, Expression.Constant(columnIndex));
        }

        /// <summary>
        /// 创建 EntityValueConverter.FromDbValue 调用表达式（通用转换兜底与聚合无元数据读取共用），生成：EntityValueConverter.FromDbValue(value, targetType)。
        /// </summary>
        internal static MethodCallExpression CreateFromDbValueCall(Expression valueExpression, Type targetType)
        {
            return Expression.Call(EntityValueConverter_FromDbValueMethod, valueExpression, Expression.Constant(targetType));
        }

        /// <summary>
        /// 创建抛出 InvalidCastException 的表达式，用于 DbNullHandling.ThrowException 模式。
        /// </summary>
        internal static UnaryExpression CreateThrowInvalidCastExceptionExpression(string propertyName, Type resultType = null)
        {
            // 最终生成表达式树（C# 伪代码）：throw new InvalidCastException("属性...")
            var constantExpr = Expression.Constant($"属性 '{propertyName}' 配置了 [Column(DbNullHandling = DbNullHandling.ThrowException)]，无法接受数据库中的 NULL 值。");
            var newExceptionExpr = Expression.New(InvalidCastExceptionConstructor, constantExpr);
            return resultType == null
                ? Expression.Throw(newExceptionExpr)
                : Expression.Throw(newExceptionExpr, resultType);
        }

        /// <summary>
        /// 创建列值读取表达式，策略分派入口，按优先级依次判定：EnumAsString → JSON → 列级转换器 → 全局转换器 → 强类型直读（getter 按实际字段类型选择，数值族不一致时对齐）→ 通用转换兜底。
        /// 强类型直读的 getter 按读取器实际字段类型选择，数值族不一致时对齐。
        /// <para>ProviderException 策略不预检 NULL（省去逐行 IsDBNull 开销），NULL 形态由读取通道决定：
        /// 类型化读取（EnumAsString/JSON/强类型直读）由提供程序抛原生异常，转换器通道由转换器自决，兜底链对非可空值类型目标抛框架异常。</para>
        /// </summary>
        internal static Expression CreateColumnReadExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata, Type fieldType)
        {
            var propertyType = columnMetadata.PropertyType;
            var effectiveType = columnMetadata.UnderlyingType ?? propertyType;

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
                : DbValueConverterRegistry.GetFromDbValueConverter(effectiveType);
            if (globalConverter != null)
                return CreateGlobalConverterExpression(readerParam, columnIndex, columnMetadata, globalConverter);

            // 5.强类型直读：类型一致按属性类型选 getter；数值族不一致按字段类型选再转属性类型，
            // 字段类型由提供程序决定，如 COUNT(*)，按属性类型选会行内抛 InvalidCastException。
            if (fieldType == null || fieldType == effectiveType)
            {
                if (GetterMethods.TryGetValue(effectiveType, out var getterMethod))
                    return CreateDirectReadExpression(readerParam, getterMethod, columnIndex, columnMetadata);
            }
            else if (TypeHelper.IsNumeric(fieldType, includeNullable: false)
                && TypeHelper.IsNumeric(effectiveType, includeNullable: false)
                && GetterMethods.TryGetValue(fieldType, out var getterMethod))
            {
                return CreateDirectReadExpression(readerParam, getterMethod, columnIndex, columnMetadata);
            }

            // 6.通用转换兜底：跨族不一致与表外类型的唯一路径
            return CreateEntityValueConverterExpression(readerParam, columnIndex, columnMetadata);
        }

        /// <summary>
        /// 创建 EnumAsString 列的读取表达式，生成：(TProperty)Enum.Parse&lt;TEnum&gt;(reader.GetString(i), true)。
        /// <para>与写侧「枚举实例 → 名称字符串」对称，Enum.Parse 忽略大小写；数字字符串（如 "1"）按数值解析，与通用兜底链的处理一致。</para>
        /// </summary>
        private static UnaryExpression CreateEnumParseReadExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata)
        {
            var enumType = columnMetadata.UnderlyingType ?? columnMetadata.PropertyType;

            // 读取名称字符串，生成：reader.GetString(columnIndex)
            var getStringCall = CreateGetStringCall(readerParam, columnIndex);

            // 解析枚举，生成：Enum.Parse<枚举>(getStringCall, true)——泛型重载返回强类型枚举值（栈上，零装箱）
            var parseCall = Expression.Call(
                Enum_ParseGenericMethod.MakeGenericMethod(enumType),
                getStringCall,
                Expression.Constant(true));

            // 最终生成表达式树（C# 伪代码）：(TProperty)Enum.Parse<TEnum>(reader.GetString(columnIndex), true)，enumType 已固化为泛型实参
            return Expression.Convert(parseCall, columnMetadata.PropertyType);
        }

        /// <summary>
        /// 创建 JSON 列的读取表达式，生成：(TProperty)JsonColumnSerializer.Deserialize(reader.GetString(i), typeof(TProperty))。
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

            // 最终生成表达式树（C# 伪代码）：(TProperty)JsonColumnSerializer.Deserialize(reader.GetString(columnIndex), typeof(TProperty))
            return Expression.Convert(deserializeCall, propertyType);
        }

        /// <summary>
        /// 创建列级转换器（[Column(ConverterType)]）的读取表达式，生成：(TProperty)converter.ConvertFrom(reader.GetValue(i))。
        /// <para>读取方式为 GetValue，存储域类型对转换器实现不可知（使用转换器的固有代价）。</para>
        /// </summary>
        private static UnaryExpression CreateColumnConverterExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata)
        {
            var propertyType = columnMetadata.PropertyType;

            // 转换器实例常量（构建元数据时创建的无状态单例，与写路径 ConvertToDb 共用同一实例）
            var converterInstance = Expression.Constant(columnMetadata.ConverterInstance);

            // 读取值，生成：reader.GetValue(columnIndex)
            var getValueCall = CreateGetValueCall(readerParam, columnIndex);

            // 调用转换器，生成：converter.ConvertFrom(reader.GetValue(columnIndex))
            var convertFromCall = Expression.Call(converterInstance, columnMetadata.ConvertFromMethod, getValueCall);

            // 最终生成表达式树（C# 伪代码）：(TProperty)converter.ConvertFrom(reader.GetValue(columnIndex))
            return Expression.Convert(convertFromCall, propertyType);
        }

        /// <summary>
        /// 创建全局转换器（DbValueConverterRegistry）的读取表达式，生成：(TProperty)globalConverter(reader.GetValue(i))。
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

            // 最终生成表达式树（C# 伪代码）：(TProperty)globalConverter.Invoke(reader.GetValue(columnIndex))
            return Expression.Convert(convertFromCall, propertyType);
        }

        /// <summary>
        /// 创建强类型直读表达式，生成：reader.GetInt32(i) 等；可空属性经 Convert 包裹为可空类型。
        /// </summary>
        private static Expression CreateDirectReadExpression(ParameterExpression readerParam, MethodInfo getterMethod, int columnIndex, ColumnMetadata columnMetadata)
        {
            var propertyType = columnMetadata.PropertyType;
            var effectiveType = columnMetadata.UnderlyingType ?? propertyType;

            // 读取值，生成：reader.GetInt32(columnIndex)。getter 按字段类型选择时返回类型可能与目标类型不一致
            //（COUNT(*) 的 int getter 对 long 属性），故经后续两段转换统一
            var getMethodCall = Expression.Call(readerParam, getterMethod, Expression.Constant(columnIndex));

            // getter 读出的值若与属性类型一致直接用（绝大多数场景）；
            // 不一致时做数值转换，能无损装进属性类型的直接转，可能丢值的（带小数、装不下）先校验，不无损就报错
            var readValue = getMethodCall.Type == effectiveType
                ? getMethodCall
                : CreateNumericConversionExpression(getMethodCall, effectiveType);

            // 最终生成（C# 伪代码）：类型一致时为 reader.GetInt32(columnIndex)；可空属性包成可空，
            // 不一致时生成：(long?)((long)reader.GetInt32(columnIndex))
            return propertyType == effectiveType
                ? readValue
                : Expression.Convert(readValue, propertyType);
        }

        /// <summary>
        /// 创建数值转换表达式，将 getter 读取值转换到属性基础类型，生成：Expression.Convert(getter, TProperty) 或 ConvertOrThrow&lt;TField, TProperty&gt;(getter)。
        /// <para>构建期按无损性分流：无损宽化（如 int → long）走 Expression.Convert（零开销），有损风险方向（小数源到整数目标、整数窄化）走行内守卫 <see cref="ConvertOrThrow"/>。</para>
        /// </summary>
        /// <param name="getterCall">getter 调用表达式，其返回类型即读取器字段实际类型（转换源类型）。</param>
        /// <param name="effectiveType">属性基础类型（可空属性已解包，转换目标类型）。</param>
        private static Expression CreateNumericConversionExpression(Expression getterCall, Type effectiveType)
        {
            var sourceIsInteger = TypeHelper.IsInteger(getterCall.Type, includeNullable: false);
            var targetIsInteger = TypeHelper.IsInteger(effectiveType, includeNullable: false);

            // 浮点/decimal 目标：直接转换，整数转过去最多丢精度不会溢出，decimal 转过去超范围会自动报错
            if (!targetIsInteger)
                return Expression.Convert(getterCall, effectiveType);

            // 整数目标：装得下（无损宽化，如 int → long）直接转换
            if (sourceIsInteger && TypeHelper.IsLosslessIntegralWidening(getterCall.Type, effectiveType))
                return Expression.Convert(getterCall, effectiveType);

            // 装不下（整数窄化）或源带小数部分：行内守卫显式报错
            var method = ConvertOrThrowMethod.MakeGenericMethod(getterCall.Type, effectiveType);
            return Expression.Call(method, getterCall);
        }

        /// <summary>
        /// 行内守卫转换数值读取值（编进委托，每行一次调用、无装箱）：无损直接转换，小数源校验小数部分为零，窄化经 checked 语义拦截超范围值。
        /// </summary>
        /// <typeparam name="TSource">字段读取类型（getter 返回类型）。</typeparam>
        /// <typeparam name="TTarget">属性基础类型（构建期分流保证为整数族）。</typeparam>
        private static TTarget ConvertOrThrow<TSource, TTarget>(TSource value)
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
        /// 创建通用转换兜底读取表达式，生成：(TProperty)EntityValueConverter.FromDbValue(reader.GetValue(i), typeof(TProperty))。
        /// <para>适用于枚举、DateTimeOffset、TimeSpan 等无专用 DbDataReader 读取方法的类型；DBNull 到非可空值类型目标由 ChangeType 抛框架异常。</para>
        /// </summary>
        private static UnaryExpression CreateEntityValueConverterExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata)
        {
            var propertyType = columnMetadata.PropertyType;

            // 读取值，生成：reader.GetValue(columnIndex)
            var getValueCall = CreateGetValueCall(readerParam, columnIndex);

            // 调用 FromDbValue(value, targetType)
            var convertCall = CreateFromDbValueCall(getValueCall, propertyType);

            // 最终生成表达式树（C# 伪代码）：(TProperty)EntityValueConverter.FromDbValue(reader.GetValue(columnIndex), typeof(TProperty))
            return Expression.Convert(convertCall, propertyType);
        }
    }
}
