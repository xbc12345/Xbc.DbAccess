using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供参数对象转换扩展，将匿名对象、字典等多种形式的参数对象统一转换为 <see cref="DbParameter"/> 数组。
    /// <para>Text 命令下自动将集合参数展开为 IN 子句的多个参数（如 @Ids 展开为 @Ids_0、@Ids_1）。</para>
    /// <para>对象参数的属性访问按（参数类型, 构建器类型）缓存：编译表达式树取值委托与带前缀参数名只构建一次，
    /// 后续调用免反射枚举与免前缀拼接分配，语义与逐次反射完全一致。</para>
    /// </summary>
    internal static class DbParameterConversionExtensions
    {
        /// <summary>
        /// 将参数（支持匿名对象、字典、DbParameter、集合等类型）转换为 DbParameter 数组。
        /// </summary>
        /// <param name="dbAccess">数据库访问接口。</param>
        /// <param name="param">参数对象。</param>
        /// <param name="sql">SQL 语句，集合展开时用于替换参数占位符。</param>
        /// <param name="commandType">命令类型。</param>
        /// <returns>DbParameter 数组，param 为 null 时返回 null。</returns>
        internal static DbParameter[] ConvertToDbParameters(this IDbAccess dbAccess, object param, ref string sql, CommandType commandType = CommandType.Text)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            if (param == null)
                return null;

            if (param is DbParameter[] dbParams)
                return dbParams;

            if (param is DbParameter dbParam)
                return new[] { dbParam };

            if (param is DbParameterCollection dbParamCollection)
                return dbParamCollection.ToArray();

            if (param is IEnumerable<DbParameter> dbParamEnumerable)
                return dbParamEnumerable.ToArray();

            if (param is IDictionary dict)
                return ConvertFromDictionary(dbAccess, dict, commandType, ref sql);

            // 基础标量类型不是参数载体，在分发链尾部显式报错：反射枚举实例属性要么为空产出空参数数组
            // （SQL 无占位符时 param 被静默忽略），要么枚举出 Year/Length 等语义无关成员产生错乱参数
            if (IsScalarType(param.GetType()))
                throw new ArgumentException($"参数不支持基础类型 '{param.GetType()}'，请使用匿名对象、字典或 DbParameter 集合等载体。", nameof(param));

            return ConvertFromObject(dbAccess, param, commandType, ref sql);
        }

        /// <summary>
        /// 判定类型是否为标量类型（值类型含枚举与自定义结构、Nullable 包装、string、数组）。
        /// </summary>
        /// <param name="type">待判定类型。</param>
        private static bool IsScalarType(Type type)
        {
            var underlying = Nullable.GetUnderlyingType(type);
            if (underlying != null)
                type = underlying;

            return type.IsValueType || type.IsArray || type == typeof(string);
        }

        /// <summary>
        /// 将字典参数（包括 Dictionary&lt;string, object&gt; 与 Hashtable 等）转换为参数数组。
        /// </summary>
        /// <param name="dbAccess">数据库访问接口。</param>
        /// <param name="dict">字典参数。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="sql">SQL 语句，集合展开时用于替换参数占位符。</param>
        private static DbParameter[] ConvertFromDictionary(IDbAccess dbAccess, IDictionary dict, CommandType commandType, ref string sql)
        {
            var parameterCollection = dbAccess.NewParameters();

            // 先登记全部键名：集合展开生成的组合参数名（如 Ids_0）需避免与用户键名重名（无论添加顺序），
            // 否则重名键会在添加时抛异常、或展开名被错位引用。
            // 经 Keys 集合取键名，规避 Cast<DictionaryEntry> 对 Dictionary<string,object> 枚举 KVP 条目的强转失败
            var allocator = new ParameterNameAllocator(dict.Keys.Cast<object>().Select(key => key?.ToString()));

            foreach (DictionaryEntry entry in dict)
            {
                var key = entry.Key?.ToString();
                if (string.IsNullOrEmpty(key))
                    continue;

                // 集合展开仅对 Text 命令有意义（存储过程的集合参数由过程自身处理）
                if (commandType == CommandType.Text && TryExpandCollection(key, entry.Value, parameterCollection, allocator, ref sql))
                    continue;

                parameterCollection.Add(key, entry.Value);
            }

            return parameterCollection.ToArray();
        }

        /// <summary>
        /// 将对象参数转换为参数数组。
        /// <para>属性名、编译取值委托与带前缀参数名按（参数类型, 构建器类型）缓存复用，热路径仅委托调用与参数物化。</para>
        /// </summary>
        /// <param name="dbAccess">数据库访问接口。</param>
        /// <param name="param">参数对象。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="sql">SQL 语句，集合展开时用于替换参数占位符。</param>
        private static DbParameter[] ConvertFromObject(IDbAccess dbAccess, object param, CommandType commandType, ref string sql)
        {
            var parameterCollection = dbAccess.NewParameters();
            var accessors = GetOrCreateAccessors(param.GetType(), parameterCollection.ParameterBuilder);

            // 先登记全部属性名：集合展开生成的组合参数名（如 Ids_0）需避免与用户属性名重名（无论属性顺序），
            // 否则重名属性会在添加时抛异常、或展开名被错位引用（缓存的名字数组与原反射枚举顺序一致）
            var allocator = new ParameterNameAllocator(accessors.PropertyNames);

            var propertyNames = accessors.PropertyNames;
            var prefixedNames = accessors.PrefixedNames;
            var getters = accessors.Getters;
            for (var i = 0; i < getters.Length; i++)
            {
                var value = getters[i](param);

                // 集合展开仅对 Text 命令有意义（存储过程的集合参数由过程自身处理）；展开逻辑按原始属性名匹配占位符
                if (commandType == CommandType.Text && TryExpandCollection(propertyNames[i], value, parameterCollection, allocator, ref sql))
                    continue;

                // 带前缀参数名直传：GetParameterName 前缀命中即原样返回，免逐次拼接分配
                parameterCollection.Add(prefixedNames[i], value);
            }

            return parameterCollection.ToArray();
        }

        /// <summary>
        /// 参数对象属性访问器集：属性名、编译取值委托与带前缀参数名，构建一次终身复用。
        /// </summary>
        private sealed class ParameterAccessors
        {
            /// <summary>原始属性名（供名称分配器登记与集合展开的占位符匹配）。</summary>
            public string[] PropertyNames;

            /// <summary>编译表达式树取值委托（索引器属性回退反射路径，保持原失败形态）。</summary>
            public Func<object, object>[] Getters;

            /// <summary>带前缀参数名（按构建器前缀预构建，直传集合 Add 免逐次拼接）。</summary>
            public string[] PrefixedNames;
        }

        /// <summary>
        /// 属性访问器缓存：键为（参数类型, 构建器类型）——属性集随参数类型固定，前缀随构建器（方言）固定。
        /// </summary>
        private static readonly ConcurrentDictionary<(Type ParamType, Type BuilderType), ParameterAccessors> AccessorCache
            = new ConcurrentDictionary<(Type, Type), ParameterAccessors>();

        /// <summary>
        /// 获取（或构建）参数类型的属性访问器集。
        /// </summary>
        /// <param name="paramType">参数对象类型。</param>
        /// <param name="parameterBuilder">参数构建器（决定参数名前缀）。</param>
        private static ParameterAccessors GetOrCreateAccessors(Type paramType, IDbParameterBuilder parameterBuilder)
        {
            return AccessorCache.GetOrAdd((paramType, parameterBuilder.GetType()), _ => BuildAccessors(paramType, parameterBuilder));
        }

        /// <summary>
        /// 构建参数类型的属性访问器集（仅首次遇到该组合时执行）。
        /// </summary>
        /// <param name="paramType">参数对象类型。</param>
        /// <param name="parameterBuilder">参数构建器。</param>
        private static ParameterAccessors BuildAccessors(Type paramType, IDbParameterBuilder parameterBuilder)
        {
            var properties = paramType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var accessors = new ParameterAccessors
            {
                PropertyNames = new string[properties.Length],
                Getters = new Func<object, object>[properties.Length],
                PrefixedNames = new string[properties.Length],
            };

            for (var i = 0; i < properties.Length; i++)
            {
                var property = properties[i];
                accessors.PropertyNames[i] = property.Name;
                accessors.PrefixedNames[i] = parameterBuilder.GetParameterName(property.Name);
                accessors.Getters[i] = CompileGetter(property);
            }

            return accessors;
        }

        /// <summary>
        /// 编译属性的取值委托（装箱为 object，与原 <c>PropertyInfo.GetValue</c> 返回形态一致）。
        /// <para>索引器属性回退反射路径：表达式树对索引属性构建即抛参数数量异常，与原 <c>GetValue</c> 的运行期失败形态保持一致。</para>
        /// </summary>
        /// <param name="property">属性信息。</param>
        private static Func<object, object> CompileGetter(PropertyInfo property)
        {
            if (property.GetIndexParameters().Length > 0)
                return instance => property.GetValue(instance);

            var instance = Expression.Parameter(typeof(object), "instance");
            var body = Expression.Convert(
                Expression.Property(Expression.Convert(instance, property.DeclaringType), property),
                typeof(object));
            return Expression.Lambda<Func<object, object>>(body, instance).Compile();
        }

        /// <summary>
        /// 尝试将集合参数展开为多个参数，并替换 SQL 中的占位符。
        /// <para>null 元素跳过不参与 IN 匹配：SQL 由调用方手写，框架不做语义增补，null 匹配与否由用户在 SQL 中显式表达
        /// （照绑 DBNull 生成 IN (@p0, NULL) 恒 UNKNOWN 同样不命中，跳过是等价且更干净的选择）。</para>
        /// <para>注意：与实体层谓词的有意差异，表达式树 Contains 含 null 元素时框架生成 (col IN (...) OR col IS NULL)
        /// 与 C# Contains 语义保持一致，此处不做该增补。</para>
        /// </summary>
        /// <param name="name">属性名称或字典键。</param>
        /// <param name="value">集合对象。</param>
        /// <param name="parameterCollection">参数集合。</param>
        /// <param name="allocator">本次参数构建共享的参数名分配器（已登记全部键名/属性名），保证展开名与用户参数互不冲突。</param>
        /// <param name="sql">SQL 语句，集合展开时用于替换参数占位符。</param>
        /// <returns>成功展开并替换占位符时返回 true，值不是集合类型时返回 false。</returns>
        private static bool TryExpandCollection(string name, object value, DbParameterCollection parameterCollection, ParameterNameAllocator allocator, ref string sql)
        {
            if (value == null)
                return false;

            // 排除字符串（字符串也是 IEnumerable<char>）
            // 排除字节数组与字符数组：它们虽实现 IEnumerable，但语义是二进制/文本块（如 BLOB 列）
            if (value is string || value is byte[] || value is char[])
                return false;

            if (value is not IEnumerable enumerable)
                return false;

            var paramNames = new List<string>();
            var index = 0;

            // 参数名基名清理：为防御异常键值（含空格/非 ASCII 字符或以数字开头），
            // 统一走 ParameterNameSanitizer（顺带补齐 p_ 前缀等缺失场景）；
            // 参数名以索引组合（如 @Ids_0、@Ids_1），经分配器保证互不冲突
            foreach (var item in enumerable)
            {
                // null 元素跳过：手写 SQL 不做语义增补，null 匹配由用户显式表达；照绑 DBNull（IN (@p0, NULL)）
                // 恒 UNKNOWN 同样不命中，跳过是等价选择。实体层 Contains 才有 (IN OR IS NULL) 析取增补（与 C# 语义一致）；
                // 全 null 集合落到下方空集合路径显式失败
                if (item == null)
                    continue;

                var itemDbParam = parameterCollection.ParameterBuilder.CreateParameter(allocator.Allocate(name, index), item);
                parameterCollection.Add(itemDbParam);
                paramNames.Add(itemDbParam.ParameterName);// 包含参数前缀的参数名，例如：@Ids_0
                index++;
            }

            var paramName = parameterCollection.ParameterBuilder.GetParameterName(name); // 完整的参数名，例如：@Ids
            if (!TryFindParameterPlaceholder(sql, paramName, out _))
                throw new ArgumentException($"SQL 语句中未包含参数名 '{paramName}'。", nameof(sql));

            // 空集合（含全 null 集合），IN (NULL) 不会匹配任何行，对于 UPDATE/DELETE 可能掩盖逻辑错误
            if (paramNames.Count == 0)
                throw new ArgumentException($"参数 '{name}' 是一个空集合，无法展开为 IN 子句，请确保集合中至少包含一个非 null 元素。", nameof(name));

            // 按词边界替换为展开后的参数列表，两种写法均支持：
            // - IN (@ids)：用户已写括号，占位符直接替换为列表
            // - IN @ids（Dapper 风格）：处于 IN 子句语境时自动补括号，方便 Dapper 用户迁移
            sql = ReplaceParameterPlaceholder(sql, paramName, string.Join(", ", paramNames));
            return true;
        }

        /// <summary>
        /// 从头引用感知地查找参数占位符（如 <c>@Ids</c>）的词边界匹配，命中时输出其起始位置：
        /// 单引号字符串字面量、双引号与反引号引用内的参数名文本不计入（如字面量 <c>'参考 @Ids 写法'</c>），
        /// 避免把字面量内容误当占位符改写而破坏 SQL 语义。
        /// <para>匹配要求占位符后紧跟非标识符字符或串尾，否则命中处是更长参数名的组成部分（如 @Ids 前缀命中 @IdsList）。</para>
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="paramName">包含前缀的完整参数名，例如 @Ids。</param>
        /// <param name="position">命中的占位符起始位置（含参数前缀）；未找到时为 -1。</param>
        private static bool TryFindParameterPlaceholder(string sql, string paramName, out int position)
        {
            position = -1;
            char quote = '\0';// 当前所在引用类型：'\0'=引用外；'\''/"'/`'=对应引用内
            var i = 0;

            while (i <= sql.Length - paramName.Length)
            {
                var c = sql[i];
                var consumed = SqlFormatter.ConsumeQuoteChar(sql, i, c, ref quote);
                if (consumed > 0)
                {
                    i += consumed;// 引用上下文：不计入占位符匹配
                    continue;
                }

                // 引用外：完整参数名匹配 + 后词边界
                if (c == paramName[0]
                    && string.CompareOrdinal(sql, i, paramName, 0, paramName.Length) == 0
                    && (i + paramName.Length == sql.Length || !SqlIdentifierHelper.IsIdentifierChar(sql[i + paramName.Length])))
                {
                    position = i;
                    return true;
                }

                i++;
            }

            return false;
        }

        /// <summary>
        /// 将 SQL 中参数占位符的全部词边界匹配替换为指定内容（引用感知单遍扫描）；
        /// 是否为展开的参数列表自动补括号由 <see cref="NeedsListParentheses"/> 判定。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="paramName">包含前缀的完整参数名，例如 @Ids。</param>
        /// <param name="replacement">替换内容。</param>
        private static string ReplaceParameterPlaceholder(string sql, string paramName, string replacement)
        {
            // 不能整串 Replace：若 SQL 中存在以当前参数名为前缀的其他参数（如 @Id 与 @IdList），
            // 整串替换会破坏该参数名，产生损坏的 SQL；引用内的占位符文本（如字面量 '参考 @Ids 写法'）
            // 同样不能替换，单遍扫描维护引用状态，仅对引用外的词边界匹配替换
            // （分段 Append：补括号若用 $"({replacement})" 插值会先分配与列表等长的临时串再拷贝，大集合场景翻倍开销）
            var sb = new StringBuilder(sql.Length);
            var copyIndex = 0;
            char quote = '\0';
            var i = 0;

            while (i < sql.Length)
            {
                var c = sql[i];
                var consumed = SqlFormatter.ConsumeQuoteChar(sql, i, c, ref quote);
                if (consumed > 0)
                {
                    i += consumed;// 引用上下文：跳过（间隙由 copyIndex 原样拷贝）
                    continue;
                }

                // 引用外：完整参数名匹配 + 后词边界
                if (c == paramName[0]
                    && string.CompareOrdinal(sql, i, paramName, 0, paramName.Length) == 0
                    && (i + paramName.Length == sql.Length || !SqlIdentifierHelper.IsIdentifierChar(sql[i + paramName.Length])))
                {
                    sb.Append(sql, copyIndex, i - copyIndex);

                    // IN (@ids) 写法已被括号包裹，原样替换；IN @ids（无括号写法）自动补括号
                    if (NeedsListParentheses(sql, i))
                        sb.Append('(').Append(replacement).Append(')');
                    else
                        sb.Append(replacement);

                    i += paramName.Length;
                    copyIndex = i;
                    continue;
                }

                i++;
            }

            sb.Append(sql, copyIndex, sql.Length - copyIndex);
            return sb.ToString();
        }

        /// <summary>
        /// 判断展开后的参数列表（如 <c>@Ids_0, @Ids_1</c>）在占位符位置是否需要自动补括号：
        /// 占位符处于 IN 关键字之后（无括号写法 <c>IN @Ids</c>）且括号尚未包裹时需要。
        /// </summary>
        /// <param name="sql">SQL 语句（替换前的原文）。</param>
        /// <param name="placeholderIndex">占位符在 SQL 中的起始位置（含参数前缀）。</param>
        private static bool NeedsListParentheses(string sql, int placeholderIndex)
        {
            var i = placeholderIndex - 1;
            while (i >= 0 && char.IsWhiteSpace(sql[i]))
            {
                i--;
            }

            if (i < 0)
                return false;

            // 已被括号包裹（IN (@Ids) 写法）：不重复补括号
            if (sql[i] == '(')
                return false;

            // 向前读取连续字母组成的单词段，要求恰为 IN 关键词（忽略大小写；NOT IN 中的 IN 同样命中）；
            // 长度前置 + 区域比较免分配：字母段更长（如 WITHIN、Valin）或更短（紧邻数字/下划线等非字母）均不命中
            var wordEnd = i;
            while (i >= 0 && char.IsLetter(sql[i]))
            {
                i--;
            }

            if (wordEnd - i != 2 || string.Compare(sql, i + 1, "IN", 0, 2, StringComparison.OrdinalIgnoreCase) != 0)
                return false;

            // 词边界：IN 前面不能是标识符字符（防止 Valin @Ids 一类的列名误判）
            if (i >= 0 && SqlIdentifierHelper.IsIdentifierChar(sql[i]))
                return false;

            return true;
        }
    }
}
