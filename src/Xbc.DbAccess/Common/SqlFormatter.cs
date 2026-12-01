using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 文本工具，提供整体缩进、首尾空白与分号清理以及引号上下文的词法判定。
    /// </summary>
    internal static class SqlFormatter
    {
        /// <summary>
        /// 判定位置 <paramref name="i"/> 处的字符是否在引用内并更新引用状态，覆盖单引号、双引号、反引号及 ''/""/`` 双写转义，
        /// 供整体缩进（<see cref="IndentLines"/>）、参数占位符替换、ORDER BY 检测等需要跳过引用内容的扫描共用。
        /// <para>返回值大于 0 表示该字符属于引用内容，调用方按返回值推进扫描位置；返回 0 表示引用外普通字符，推进 1。</para>
        /// <para>MySQL 的 <c>\'</c> 转义与 SQL Server 方括号标识符未处理，可能误判引用边界；
        /// 框架内 SQL 的值均参数化传递，此类场景罕见。</para>
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="i">当前扫描位置。</param>
        /// <param name="c">当前字符（sql[i]）。</param>
        /// <param name="quote">引用状态由调用方跨循环持有，'\0' 表示引用外，否则为当前所处的引号字符。</param>
        /// <returns>本次消耗的字符数，引用内为 1（双写转义对为 2），引用外为 0。</returns>
        public static int ConsumeQuoteChar(string sql, int i, char c, ref char quote)
        {
            if (quote != '\0')
            {
                if (c == quote)
                {
                    // 双写转义，两个引号字符一并消费，引用继续
                    if (i + 1 < sql.Length && sql[i + 1] == quote)
                        return 2;

                    quote = '\0';// 引用闭合
                }

                return 1;
            }

            // 引用起始字符为单引号（字符串字面量）、双引号（标准标识符 / MySQL 字符串）、反引号（MySQL 标识符）
            if (c == '\'' || c == '"' || c == '`')
            {
                quote = c;
                return 1;
            }

            return 0;
        }

        /// <summary>
        /// 为多行 SQL 的每一行（含首行）前置缩进（每层 4 个空格），供派生表等嵌套场景对齐层级。
        /// 引用内的换行不缩进（避免改变字面值），换行符原样保留（不转换 CRLF/LF）。
        /// </summary>
        /// <param name="sql">SQL 语句，可多行。</param>
        /// <param name="levels">缩进层数，小于 1 时不缩进、原样返回。</param>
        /// <returns>缩进后的 SQL。</returns>
        public static string IndentLines(string sql, int levels = 1)
        {
            if (levels < 1)
                return sql;

            var indent = string.Empty;
            for (var l = 0; l < levels; l++)
            {
                indent += "    ";
            }

            // 单行 SQL 无需逐字符扫描，直接拼接
            if (!sql.Contains('\n'))
                return indent + sql;

            // 多行时引用感知扫描，仅给引用外的换行补缩进，换行符原样输出
            var result = new StringBuilder(sql.Length + indent.Length * 4);
            result.Append(indent);

            char quote = '\0';
            var i = 0;
            while (i < sql.Length)
            {
                var c = sql[i];
                var consumed = ConsumeQuoteChar(sql, i, c, ref quote);
                if (consumed > 0)
                {
                    result.Append(sql, i, consumed);// 引用内容原样输出
                    i += consumed;
                    continue;
                }

                result.Append(c);

                if (c == '\n')
                    result.Append(indent);

                i++;
            }

            return result.ToString();
        }

        /// <summary>
        /// 移除 SQL 首部空白；<paramref name="removeSemicolon"/> 为 true 时同时移除尾部空白与分号（无论交错顺序），否则仅移除尾部空白。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="removeSemicolon">是否连同尾部空白一并移除末尾分号。</param>
        /// <returns>剪裁后的 SQL。</returns>
        public static string TrimSql(string sql, bool removeSemicolon = true)
        {
            // 尾部空白与分号可能交错出现（如 "; \t ; \r"），空白字符集合无法穷举传入 TrimEnd，用 char.IsWhiteSpace 从尾部回扫一次完成
            var start = 0;
            var end = sql.Length - 1;

            while (start <= end && char.IsWhiteSpace(sql[start]))
            {
                start++;
            }

            if (removeSemicolon)
            {
                while (end >= start && (char.IsWhiteSpace(sql[end]) || sql[end] == ';'))
                {
                    end--;
                }
            }
            else
            {
                while (end >= start && char.IsWhiteSpace(sql[end]))
                {
                    end--;
                }
            }

            // 未剪裁时返回原引用，避免无谓拷贝
            return start == 0 && end == sql.Length - 1
                ? sql
                : sql.Substring(start, end - start + 1);
        }
    }
}
