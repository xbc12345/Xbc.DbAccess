// namespace Xbc.DbAccess
// {
//     /// <summary>
//     /// SQL 语句辅助：ORDER BY 子句检测（大小写不敏感、词边界、引用感知），供实体查询与手写 SQL 分页等场景共用。
//     /// </summary>
//     internal static class SqlStatementHelper
//     {
//         /// <summary>
//         /// 检测 SQL 是否包含 ORDER BY 子句（大小写不敏感，词边界匹配）；
//         /// 引用内的「ORDER BY」文本不计入，避免字面量内容误拒合法 SQL。
//         /// <para>三种非语句语境同样不计入（均为包裹前提检测的误拒源）：
//         /// ① OVER 括号规格（窗口函数成分，派生表包裹后仍合法）；
//         /// ② 方括号标识符引用（SQL Server，内容是标识符/字面量容器非语句结构）；
//         /// ③ 注释（行注释与块注释内容不参与语句结构）。</para>
//         /// </summary>
//         /// <param name="sql">SQL 语句。</param>
//         public static bool ContainsOrderByClause(string sql)
//         {
//             // 单遍扫描维护引用状态，仅对引用外独立成词的 ORDER 验证紧随的 BY（忽略中间空白）
//             // （词边界与 \bORDER\s+BY\b 正则等价，REORDER/ORDERED/ORDERBY/ORDER BYE 均不命中）
//             var length = sql.Length;
//             char quote = '\0';// 当前所在引用类型：'\0'=引用外；'\''/"'/`'=对应引用内
//             var i = 0;

//             while (i < length)
//             {
//                 var c = sql[i];

//                 // 引用外：行注释 -- 跳到行尾（内容不参与语句结构）
//                 if (quote == '\0' && c == '-' && i + 1 < length && sql[i + 1] == '-')
//                 {
//                     i += 2;
//                     while (i < length && sql[i] != '\n')
//                     {
//                         i++;
//                     }

//                     continue;
//                 }

//                 // 引用外：块注释 /* 跳到 */（未闭合时扫描到语句尾，手写破损 SQL 由数据库报语法错误）
//                 if (quote == '\0' && c == '/' && i + 1 < length && sql[i + 1] == '*')
//                 {
//                     i += 2;
//                     while (i + 1 < length && !(sql[i] == '*' && sql[i + 1] == '/'))
//                     {
//                         i++;
//                     }

//                     i += 2;
//                     continue;
//                 }

//                 // 引用外：方括号标识符引用（SQL Server），整体跳过；]] 双写转义表示字面 ]（与 ConsumeQuoteChar 的双写语义对齐）
//                 if (quote == '\0' && c == '[')
//                 {
//                     var j = i + 1;
//                     while (j < length)
//                     {
//                         if (sql[j] == ']')
//                         {
//                             if (j + 1 < length && sql[j + 1] == ']')
//                             {
//                                 j += 2;
//                                 continue;
//                             }

//                             break;
//                         }

//                         j++;
//                     }

//                     i = j >= length ? length : j + 1;
//                     continue;
//                 }

//                 var consumed = SqlFormatter.ConsumeQuoteChar(sql, i, c, ref quote);
//                 if (consumed > 0)
//                 {
//                     i += consumed;// 引用上下文：不计入关键词检测
//                     continue;
//                 }

//                 // 引用外：独立成词的 OVER 候选——其后括号规格是窗口函数成分（ORDER BY 是规格语法的组成部分而非语句子句），
//                 // 派生表包裹后仍合法，整段跳过不检测；无括号跟随（标识符 Over）则继续常规扫描
//                 if ((c == 'O' || c == 'o')
//                     && (i == 0 || !SqlIdentifierHelper.IsIdentifierChar(sql[i - 1]))
//                     && i + 4 <= length
//                     && string.Compare(sql, i, "OVER", 0, 4, StringComparison.OrdinalIgnoreCase) == 0
//                     && (i + 4 == length || !SqlIdentifierHelper.IsIdentifierChar(sql[i + 4])))
//                 {
//                     var overParenIndex = i + 4;
//                     while (overParenIndex < length && char.IsWhiteSpace(sql[overParenIndex]))
//                         overParenIndex++;

//                     if (overParenIndex < length && sql[overParenIndex] == '(')
//                     {
//                         i = SkipParenthesizedSpan(sql, overParenIndex, ref quote);
//                         continue;
//                     }
//                 }

//                 // 引用外：独立成词的 ORDER 候选（词首、词尾均不紧贴标识符字符）
//                 if ((c == 'O' || c == 'o')
//                     && (i == 0 || !SqlIdentifierHelper.IsIdentifierChar(sql[i - 1]))
//                     && i + 5 <= length
//                     && string.Compare(sql, i, "ORDER", 0, 5, StringComparison.OrdinalIgnoreCase) == 0
//                     && (i + 5 == length || !SqlIdentifierHelper.IsIdentifierChar(sql[i + 5])))
//                 {
//                     var j = i + 5;
//                     while (j < length && char.IsWhiteSpace(sql[j]))
//                     {
//                         j++;
//                     }

//                     if (j + 2 <= length
//                         && string.Compare(sql, j, "BY", 0, 2, StringComparison.OrdinalIgnoreCase) == 0
//                         && (j + 2 == length || !SqlIdentifierHelper.IsIdentifierChar(sql[j + 2])))
//                         return true;
//                 }

//                 i++;
//             }

//             return false;
//         }

//         /// <summary>
//         /// 跳过括号包裹片段（OVER 窗口规格等），返回配对右括号之后的索引；括号深度计数期间引用状态照常维护
//         /// （字面量内的括号不计数，与主循环同一引用语义）。未闭合时扫描到语句尾。
//         /// </summary>
//         /// <param name="sql">SQL 语句。</param>
//         /// <param name="openIndex">左括号索引。</param>
//         /// <param name="quote">引用状态（跨调用维护）。</param>
//         private static int SkipParenthesizedSpan(string sql, int openIndex, ref char quote)
//         {
//             var depth = 1;
//             var i = openIndex + 1;
//             var length = sql.Length;

//             while (i < length && depth > 0)
//             {
//                 var consumed = SqlFormatter.ConsumeQuoteChar(sql, i, sql[i], ref quote);
//                 if (consumed > 0)
//                 {
//                     i += consumed;
//                     continue;
//                 }

//                 var c = sql[i];
//                 if (c == '(')
//                     depth++;
//                 else if (c == ')')
//                     depth--;

//                 i++;
//             }

//             return i;
//         }
//     }
// }
