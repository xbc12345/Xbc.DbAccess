using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供参数对象转换扩展，将匿名对象、字典等多种形式的参数对象统一转换为 <see cref="DbParameter"/> 数组。
    /// <para>Text 命令下集合参数自动展开为 IN 子句的多个参数（如 @Ids 展开为 @Ids_0、@Ids_1）。</para>
    /// </summary>
    internal static class DbParameterConversionExtensions
    {
        /// <summary>
        /// 参数对象属性访问器集。
        /// </summary>
        private sealed class ParameterAccessors
        {
            /// <summary>原始属性名。</summary>
            public string[] PropertyNames;

            /// <summary>编译表达式树取值委托。</summary>
            public Func<object, object>[] Getters;

            /// <summary>带前缀的参数名。</summary>
            public string[] ParameterNames;
        }

        /// <summary>
        /// 属性访问器缓存：键为（参数类型, 构建器类型）——属性集随参数类型固定，前缀随构建器（方言）固定。
        /// </summary>
        private static readonly ConcurrentDictionary<(Type ParamType, Type BuilderType), ParameterAccessors> AccessorCache
            = new ConcurrentDictionary<(Type, Type), ParameterAccessors>();

        /// <summary>
        /// 将参数对象转换为 DbParameter 数组，集合参数展开时替换 SQL 中的占位符。
        /// </summary>
        internal static DbParameter[] ConvertToDbParameters(this IDbAccess dbAccess, object param, ref string sql, CommandType commandType = CommandType.Text)
        {
            if (param == null)
                return null;

            if (param is DbParameter[] parameters)
                return parameters;

            if (param is DbParameter parameter)
                return new[] { parameter };

            if (param is IEnumerable<DbParameter> paramCollection)
                return paramCollection.ToArray();

            // 字典参数（泛型 Dictionary 与非泛型 Hashtable 共同实现的接口）：键为参数名、值为参数值
            if (param is IDictionary dict)
                return ConvertFromDictionary(dbAccess, dict, commandType, ref sql);

            // 标量不是参数载体：按对象转换会产出空参数数组或 Year/Length 等错乱参数，显式报错引导
            if (IsScalarType(param.GetType()))
                throw new ArgumentException($"参数不支持基础类型 '{param.GetType()}'。", nameof(param));

            // 兜底路径：普通对象/匿名对象按公共属性逐个转参数
            return ConvertFromObject(dbAccess, param, commandType, ref sql);
        }

        /// <summary>
        /// 判定类型是否为标量类型（值类型含枚举与自定义结构、Nullable 包装、string、数组）。
        /// </summary>
        private static bool IsScalarType(Type type)
        {
            var underlying = Nullable.GetUnderlyingType(type);
            if (underlying != null)
                type = underlying;

            return type.IsValueType || type.IsArray || type == typeof(string);
        }

        /// <summary>
        /// 将字典参数转换为参数数组，键为参数名、值为参数值，集合值展开时替换 SQL 中的占位符。
        /// </summary>
        private static DbParameter[] ConvertFromDictionary(IDbAccess dbAccess, IDictionary dict, CommandType commandType, ref string sql)
        {
            var parameterBuilder = dbAccess.ProviderFactory.ParameterBuilder;

            // 先登记全部键名：集合展开生成的组合参数名（如 Ids_0）需避开用户键名，否则重名会抛异常或错位引用
            var allocator = new ParameterNameAllocator(dict.Keys.Cast<object>().Select(key => key?.ToString()));
            var parameters = new List<DbParameter>();

            foreach (DictionaryEntry entry in dict)
            {
                var key = entry.Key?.ToString();
                if (string.IsNullOrEmpty(key))
                    continue;

                // 集合展开仅对 Text 命令有意义（存储过程的集合参数由过程自身处理）；null 值直接按普通参数处理
                if (commandType == CommandType.Text && entry.Value != null)
                {
                    if (TryExpandCollection(key, entry.Value, parameterBuilder, allocator, ref sql, out var expandedParameters))
                    {
                        parameters.AddRange(expandedParameters);
                        continue;
                    }
                }

                parameters.Add(parameterBuilder.CreateParameter(key, entry.Value));
            }

            return parameters.ToArray();
        }

        /// <summary>
        /// 尝试将集合值展开为多个参数并替换 SQL 中的占位符，null 元素跳过不参与 IN 匹配（SQL 由调用方手写，
        /// 不做语义增补，与实体层 Contains 生成 IS NULL 析取的语义有意不同）；值不是集合类型时返回 false。
        /// </summary>
        private static bool TryExpandCollection(
            string name,
            object value,
            IDbParameterBuilder parameterBuilder,
            ParameterNameAllocator allocator,
            ref string sql,
            out List<DbParameter> expandedParameters)
        {
            expandedParameters = null;

            if (value is string || value is byte[] || value is char[])
                return false;

            if (value is not IEnumerable enumerable)
                return false;

            expandedParameters = new List<DbParameter>();
            var parameterNames = new List<string>();
            var index = 0;

            // 遍历集合元素，展开为多个参数
            foreach (var item in enumerable)
            {
                // null 元素跳过：手写 SQL 不做语义增补，全 null 集合走下方空集合报错
                if (item == null)
                    continue;

                var p = parameterBuilder.CreateParameter(allocator.Allocate(name, index), item);
                expandedParameters.Add(p);
                parameterNames.Add(p.ParameterName);
                index++;
            }

            if (parameterNames.Count == 0)
                throw new ArgumentException($"参数 '{name}' 未包含有效元素，无法展开为 IN 子句，请确保集合中至少包含一个非 null 元素。", nameof(name));

            // 支持 IN (@ids) 与 IN @ids（Dapper 风格）两种写法，后者自动补括号
            var placeholderName = parameterBuilder.GetParameterName(name);
            if (!TryReplaceParameterPlaceholder(ref sql, placeholderName, string.Join(", ", parameterNames)))
                throw new ArgumentException($"SQL 语句中未包含参数名 '{placeholderName}'。", nameof(sql));

            return true;
        }

        /// <summary>
        /// 将 SQL 中指定参数占位符的全部词边界匹配替换为指定内容（引用感知单遍扫描，无括号写法自动补括号）；
        /// 未命中时返回 false 且 SQL 原样保留。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="placeholderName">包含前缀的完整参数名（如 @Ids）。</param>
        /// <param name="replacement">展开后的参数列表（如 @Ids_0、@Ids_1）。</param>
        private static bool TryReplaceParameterPlaceholder(ref string sql, string placeholderName, string replacement)
        {
            var sb = new StringBuilder(sql.Length);
            var copyIndex = 0;
            char quote = '\0';
            var i = 0;
            var matched = false;

            while (i <= sql.Length - placeholderName.Length)
            {
                var c = sql[i];
                var consumed = SqlFormatter.ConsumeQuoteChar(sql, i, c, ref quote);
                if (consumed > 0)
                {
                    i += consumed;// 引用上下文：跳过（间隙由 copyIndex 原样拷贝）
                    continue;
                }

                // 引用外：首字符预筛，命中才做完整比较（免每字符 CompareOrdinal）
                if (c == placeholderName[0])
                {
                    // 完整参数名匹配 + 后词边界：占位符后须是 SQL 结尾或非标识符字符（@Ids 不能命中 @IdsList 的前缀段）
                    var wordEnd = i + placeholderName.Length;
                    if (string.CompareOrdinal(sql, i, placeholderName, 0, placeholderName.Length) == 0
                        && (wordEnd == sql.Length || !SqlIdentifierHelper.IsIdentifierChar(sql[wordEnd])))
                    {
                        sb.Append(sql, copyIndex, i - copyIndex);

                        // IN (@ids) 写法已被括号包裹，原样替换；IN @ids（无括号写法）自动补括号
                        if (NeedsListParentheses(sql, i))
                            sb.Append('(').Append(replacement).Append(')');
                        else
                            sb.Append(replacement);

                        i += placeholderName.Length;
                        copyIndex = i;
                        matched = true;
                        continue;
                    }
                }

                i++;
            }

            // 拷贝剩余部分
            if (matched)
            {
                sb.Append(sql, copyIndex, sql.Length - copyIndex);
                sql = sb.ToString();
            }

            return matched;
        }

        /// <summary>
        /// 判断占位符位置是否需要为展开的参数列表自动补括号，仅当占位符处于 IN 关键字之后
        /// （无括号写法 IN @Ids）且尚未被括号包裹时需要。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="placeholderIndex">占位符在 SQL 中的起始位置。</param>
        private static bool NeedsListParentheses(string sql, int placeholderIndex)
        {
            // 向前读取第一个非空白字符，用户输入的 SQL 在 IN 和参数之间可能含有多个空格/换行
            var i = placeholderIndex - 1;
            while (i >= 0 && char.IsWhiteSpace(sql[i]))
            {
                i--;
            }

            if (i < 0)
                return false;

            // 已被括号包裹的 IN (@Ids) 写法，不重复补括号
            if (sql[i] == '(')
                return false;

            // 词段须恰为 IN（N/n + I/i，NOT IN 中的 IN 同样命中），且 IN 前不能是标识符字符（防止 Val_IN @Ids 一类的列名误判）
            if (sql[i] != 'N' && sql[i] != 'n')
                return false;

            if (i < 1 || (sql[i - 1] != 'I' && sql[i - 1] != 'i'))
                return false;

            return i < 2 || !SqlIdentifierHelper.IsIdentifierChar(sql[i - 2]);
        }

        /// <summary>
        /// 将对象参数转换为参数数组，按公共属性逐个转换，集合属性展开时替换 SQL 中的占位符。
        /// </summary>
        private static DbParameter[] ConvertFromObject(IDbAccess dbAccess, object param, CommandType commandType, ref string sql)
        {
            var parameterBuilder = dbAccess.ProviderFactory.ParameterBuilder;

            // 先登记全部属性名：集合展开生成的组合参数名（如 Ids_0）需避开用户属性名，否则重名会抛异常或错位引用
            var accessors = GetOrCreateAccessors(param.GetType(), parameterBuilder);
            var allocator = new ParameterNameAllocator(accessors.PropertyNames);
            var parameters = new List<DbParameter>();

            var propertyNames = accessors.PropertyNames;
            var parameterNames = accessors.ParameterNames;
            var getters = accessors.Getters;

            for (var i = 0; i < getters.Length; i++)
            {
                var value = getters[i](param);

                // 集合展开仅对 Text 命令有意义（存储过程的集合参数由过程自身处理）；展开逻辑按原始属性名匹配占位符，null 值直接按普通参数处理
                if (commandType == CommandType.Text && value != null)
                {
                    if (TryExpandCollection(propertyNames[i], value, parameterBuilder, allocator, ref sql, out var expandedParameters))
                    {
                        parameters.AddRange(expandedParameters);
                        continue;
                    }
                }

                // 带前缀参数名直传：GetParameterName 前缀命中即原样返回，免逐次拼接分配
                parameters.Add(parameterBuilder.CreateParameter(parameterNames[i], value));
            }

            return parameters.ToArray();
        }

        /// <summary>
        /// 从缓存获取指定参数类型的属性访问器集，未命中时构建。
        /// </summary>
        private static ParameterAccessors GetOrCreateAccessors(Type paramType, IDbParameterBuilder parameterBuilder)
        {
            return AccessorCache.GetOrAdd((paramType, parameterBuilder.GetType()), _ => BuildAccessors(paramType, parameterBuilder));
        }

        /// <summary>
        /// 构建属性访问器集。
        /// </summary>
        private static ParameterAccessors BuildAccessors(Type paramType, IDbParameterBuilder parameterBuilder)
        {
            // 筛选普通属性：无 getter 的取值必抛，索引器的取值需索引参数
            var properties = paramType
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                .ToArray();
            var accessors = new ParameterAccessors
            {
                PropertyNames = new string[properties.Length],
                Getters = new Func<object, object>[properties.Length],
                ParameterNames = new string[properties.Length],
            };

            for (var i = 0; i < properties.Length; i++)
            {
                var property = properties[i];
                accessors.PropertyNames[i] = property.Name;
                accessors.ParameterNames[i] = parameterBuilder.GetParameterName(property.Name);
                accessors.Getters[i] = ReflectionHelper.CompilePropertyGetter(property);
            }

            return accessors;
        }
    }
}
