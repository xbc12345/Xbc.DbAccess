using System.Data;
using System.Data.Common;
using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供 FormattableString 插值参数化执行扩展，插值占位符一律转为参数，值永不进入 SQL 文本。
    /// <para>插值 SQL 必须以 $"..." 字面量在调用处直接书写，占位符只能是值（标量/集合/null，集合自动展开为 IN 参数列表），不能落在 SQL 字符串字面量内，也不能承载列名/表名等标识符。</para>
    /// </summary>
    public static class DbAccessInterpolatedExtensions
    {
        /// <summary>
        /// 占位符编号以此为前缀（fs_0、fs_1…），经方言 ParameterBuilder 补齐前缀后写入 SQL 骨架。
        /// </summary>
        private const string InterpolatedParameterBaseName = "fs";

        /// <summary>
        /// 执行插值参数化的非查询 SQL 语句，返回受影响的行数。
        /// </summary>
        public static Task<int> ExecuteNonQueryInterpolatedAsync(this IDbAccess dbAccess, FormattableString interpolatedSql, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNull(interpolatedSql, nameof(interpolatedSql));

            var (sql, placeholderValues) = ResolveInterpolatedSql(dbAccess, interpolatedSql);
            return dbAccess.ExecuteNonQueryAsync(sql, placeholderValues, cancellationToken);
        }

        /// <summary>
        /// 执行插值参数化的查询 SQL 语句，返回结果集中的第一行第一列。
        /// </summary>
        public static Task<object> ExecuteScalarInterpolatedAsync(this IDbAccess dbAccess, FormattableString interpolatedSql, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNull(interpolatedSql, nameof(interpolatedSql));

            var (sql, placeholderValues) = ResolveInterpolatedSql(dbAccess, interpolatedSql);
            return dbAccess.ExecuteScalarAsync(sql, placeholderValues, cancellationToken);
        }

        /// <summary>
        /// 执行插值参数化的查询 SQL 语句，返回结果集中的第一行第一列并转换为指定的类型。
        /// </summary>
        public static async Task<T> ExecuteScalarInterpolatedAsync<T>(this IDbAccess dbAccess, FormattableString interpolatedSql, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNull(interpolatedSql, nameof(interpolatedSql));

            var (sql, placeholderValues) = ResolveInterpolatedSql(dbAccess, interpolatedSql);
            return await dbAccess.ExecuteScalarAsync<T>(sql, placeholderValues, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 执行插值参数化的查询 SQL 语句，返回 <see cref="DbDataReader"/>。
        /// </summary>
        public static Task<DbDataReader> ExecuteReaderInterpolatedAsync(this IDbAccess dbAccess, FormattableString interpolatedSql, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNull(interpolatedSql, nameof(interpolatedSql));

            var (sql, placeholderValues) = ResolveInterpolatedSql(dbAccess, interpolatedSql);
            return dbAccess.ExecuteReaderAsync(sql, placeholderValues, cancellationToken);
        }

        /// <summary>
        /// 执行插值参数化的查询 SQL 语句，返回 <see cref="DataSet"/>。
        /// </summary>
        public static Task<DataSet> ExecuteDataSetInterpolatedAsync(this IDbAccess dbAccess, FormattableString interpolatedSql, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNull(interpolatedSql, nameof(interpolatedSql));

            var (sql, placeholderValues) = ResolveInterpolatedSql(dbAccess, interpolatedSql);
            return dbAccess.ExecuteDataSetAsync(sql, placeholderValues, cancellationToken);
        }

        /// <summary>
        /// 把 <see cref="FormattableString.Format"/> 中的 <c>{N}</c> 占位符替换为方言前缀参数名（fs_N），返回 SQL 文本与占位符值字典（无占位符时为 null）。
        /// </summary>
        internal static (string Sql, Dictionary<string, object> PlaceholderValues) ResolveInterpolatedSql(IDbAccess dbAccess, FormattableString interpolatedSql)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNull(interpolatedSql, nameof(interpolatedSql));

            var args = interpolatedSql.GetArguments();
            if (args.Length == 0)
                return (interpolatedSql.ToString(), null);

            var format = interpolatedSql.Format;
            var sb = new StringBuilder(format.Length + args.Length * 8);
            var placeholderValues = new Dictionary<string, object>(args.Length);
            char quote = '\0';// 引用状态跨循环维护（SQL 引号是源码原文，不像花括号被编译器转义）：'\0' = 引用外；'\''/"'/`' = 对应引用内

            var i = 0;
            while (i < format.Length)
            {
                var c = format[i];

                // {{ 与 }} 是 FormattableString 骨架级转义（编译器对源码字面花括号的编码），与 SQL 引用无关，
                // 字面量内同样必须反转义（如 JSON 字面量 '{{"a":1}}' 应还原为 {"a":1}），故先于引用状态处理；
                // 正因字面花括号只会以转义形式出现，骨架中未转义的 {N} 必定是占位符，花括号解析无需 SQL 词法参与
                if (c == '{' && i + 1 < format.Length && format[i + 1] == '{')
                {
                    sb.Append('{');
                    i += 2;
                    continue;
                }

                if (c == '}' && i + 1 < format.Length && format[i + 1] == '}')
                {
                    sb.Append('}');
                    i += 2;
                    continue;
                }

                if (c == '{')
                {
                    // 占位符必须位于引用外：引用内的参数引用不会绑定值（'%@fs_0%' 是普通文本而非参数）
                    if (quote != '\0')
                        throw new NotSupportedException($"插值占位符不能位于 SQL 字符串字面量内，请把整个字面量作为插值值，如 \"... LIKE " + "{pattern}" + "\"（通配符并入值）。");

                    // {N} / {N,align} / {N:format} → 参数占位符（对齐与格式说明符无参数化语义，只跳过不参与文本）
                    var scan = i + 1;
                    var numberStart = scan;
                    while (scan < format.Length && char.IsDigit(format[scan]))
                    {
                        scan++;
                    }

                    if (scan == numberStart)
                    {
                        // 非数字的孤立 {（编译器不会产出，手工构建的骨架宽松处理），按字面拷贝
                        sb.Append('{');
                        i++;
                        continue;
                    }

                    var numberText = format.Substring(numberStart, scan - numberStart);
                    if (!int.TryParse(numberText, out var placeholderIndex))
                        throw new ArgumentException($"插值占位符编号 '{numberText}' 超出 32 位整数范围，插值 SQL 非法。", nameof(interpolatedSql));

                    if (placeholderIndex >= args.Length)
                        throw new ArgumentException($"插值占位符编号 {placeholderIndex} 超出提供的值个数（{args.Length}），插值 SQL 非法。", nameof(interpolatedSql));

                    var baseName = $"{InterpolatedParameterBaseName}_{placeholderIndex}";
                    sb.Append(dbAccess.ProviderFactory.ParameterBuilder.GetParameterName(baseName));
                    placeholderValues[baseName] = args[placeholderIndex];

                    // 跳过对齐/格式说明符段至闭括号（说明符内不含花括号，取首个 } 即闭）
                    while (scan < format.Length && format[scan] != '}')
                    {
                        scan++;
                    }

                    if (scan >= format.Length)
                        throw new ArgumentException("插值占位符缺少右花括号 '}'，插值 SQL 非法。", nameof(interpolatedSql));

                    i = scan + 1;
                    continue;
                }

                // 引用状态推进：引用内字符（含引号与双写转义）由 ConsumeQuoteChar 消费拷贝，引用外返回 0 落到下方逐字拷贝
                var consumed = SqlFormatter.ConsumeQuoteChar(format, i, c, ref quote);
                if (consumed > 0)
                {
                    sb.Append(format, i, consumed);
                    i += consumed;
                    continue;
                }

                sb.Append(c);
                i++;
            }

            return (sb.ToString(), placeholderValues);
        }
    }
}
