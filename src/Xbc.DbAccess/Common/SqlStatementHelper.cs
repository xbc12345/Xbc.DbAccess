namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 语句辅助：ORDER BY 子句检测（大小写不敏感、词边界、引用感知），供实体查询与手写 SQL 分页等场景共用。
    /// </summary>
    internal static class SqlStatementHelper
    {
        /// <summary>
        /// 检测 SQL 是否包含 ORDER BY 子句（大小写不敏感，词边界匹配）；
        /// 引用内的「ORDER BY」文本不计入，避免字面量内容误拒合法 SQL。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        public static bool ContainsOrderByClause(string sql)
        {
            // 单遍扫描维护引用状态，仅对引用外独立成词的 ORDER 验证紧随的 BY（忽略中间空白）
            // （词边界与 \bORDER\s+BY\b 正则等价，REORDER/ORDERED/ORDERBY/ORDER BYE 均不命中）
            var length = sql.Length;
            char quote = '\0';// 当前所在引用类型：'\0'=引用外；'\''/"'/`'=对应引用内
            var i = 0;

            while (i < length)
            {
                var c = sql[i];
                var consumed = SqlFormatter.ConsumeQuoteChar(sql, i, c, ref quote);
                if (consumed > 0)
                {
                    i += consumed;// 引用上下文：不计入关键词检测
                    continue;
                }

                // 引用外：独立成词的 ORDER 候选（词首、词尾均不紧贴标识符字符）
                if ((c == 'O' || c == 'o')
                    && (i == 0 || !SqlIdentifierHelper.IsIdentifierChar(sql[i - 1]))
                    && i + 5 <= length
                    && string.Compare(sql, i, "ORDER", 0, 5, StringComparison.OrdinalIgnoreCase) == 0
                    && (i + 5 == length || !SqlIdentifierHelper.IsIdentifierChar(sql[i + 5])))
                {
                    var j = i + 5;
                    while (j < length && char.IsWhiteSpace(sql[j]))
                    {
                        j++;
                    }

                    if (j + 2 <= length
                        && string.Compare(sql, j, "BY", 0, 2, StringComparison.OrdinalIgnoreCase) == 0
                        && (j + 2 == length || !SqlIdentifierHelper.IsIdentifierChar(sql[j + 2])))
                        return true;
                }

                i++;
            }

            return false;
        }
    }
}
