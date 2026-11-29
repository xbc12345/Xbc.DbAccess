using System.Text;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 窗口查询语句组装方言（无状态单例，经 <see cref="OracleSqlBuilder.Window"/> 挂载）。
    /// </summary>
    internal sealed class OracleWindowSqlBuilder : WindowSqlBuilderBase
    {
        /// <summary>
        /// Oracle 窗口查询语句组装方言实例。
        /// </summary>
        public static readonly OracleWindowSqlBuilder Instance = new OracleWindowSqlBuilder();

        /// <summary>
        ///
        /// </summary>
        private OracleWindowSqlBuilder() : base(OracleDialect.Instance)
        {
        }

        /// <summary>
        /// 构建方言特定的窗口查询语句（分页与 Skip/Take 共享的核心）：
        /// Oracle 12c+ 用 OFFSET/FETCH，11g 及以下用 ROWNUM 兼容形态。
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句（已修剪），不得自带顶层 ORDER BY。</param>
        /// <param name="offset">跳过的行数（分页换算或 Skip 直传）。</param>
        /// <param name="fetch">取回的行数（分页为 pageSize，Skip/Take 为查询级 Take）。</param>
        /// <param name="orderBy">ORDER BY 子句。</param>
        /// <param name="appendRowOrder">是否保证输出行序。</param>
        /// <param name="serverInfo">服务器信息。</param>
        /// <returns></returns>
        protected override string BuildWindowSqlCore(string querySql,
            int offset,
            int fetch,
            string orderBy,
            bool appendRowOrder,
            DbServerInfo serverInfo = null)
        {
            if (IsOffsetAndFetchSupported(serverInfo))
            {
                // 对于 Oracle 12c 及以上版本，使用 OFFSET 和 FETCH NEXT 实现分页
                // 注意：Oracle 的内联视图（派生表）别名不允许使用 AS 关键字，直接跟别名
                var subqueryAlias = SqlIdentifierHelper.Generate("q");
                var sqlBuilder = new StringBuilder();
                sqlBuilder.AppendLine($"SELECT * FROM (");
                sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql));
                sqlBuilder.AppendLine($") {subqueryAlias}");
                sqlBuilder.AppendLine($"ORDER BY {orderBy}");
                sqlBuilder.AppendLine($"OFFSET {offset} ROWS");
                sqlBuilder.AppendLine($"FETCH NEXT {fetch} ROWS ONLY");
                return sqlBuilder.ToString();
            }
            else
            {
                long endRow = offset + fetch;// 计算结束行号

                // 使用 ROWNUM 实现，兼容 Oracle 11g 及以下版本
                // querySql 由调用方保证不带顶层 ORDER BY（见方法说明），排序在此处唯一追加
                // 内层别名与行号别名带随机段防撞：实体列名恰为 t/rn（Oracle 未引用别名折叠为大写 T/RN，
                // 声明为精确 "T"/"RN" 时相撞）时固定别名会产生内联视图列名重复（ORA-00918）
                var innerAlias = SqlIdentifierHelper.Generate("t");
                var rowNumberAlias = SqlIdentifierHelper.Generate("rn");

                var sqlBuilder = new StringBuilder();
                sqlBuilder.AppendLine("SELECT * FROM (");
                sqlBuilder.AppendLine($"    SELECT {innerAlias}.*, ROWNUM AS {rowNumberAlias} FROM (");

                // 添加原始查询 + 排序
                sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql, 2));
                sqlBuilder.AppendLine($"        ORDER BY {orderBy}");
                sqlBuilder.AppendLine($"    ) {innerAlias}");
                sqlBuilder.AppendLine($"    WHERE ROWNUM <= {endRow}");
                sqlBuilder.AppendLine($") WHERE {rowNumberAlias} > {offset}");

                // 顶层排序契约：行序必须等于排序键序——最外层若不显式 ORDER BY，过滤后行集的行序在 SQL 语义上
                // 不保证（ROWNUM 的分配序无输出序契约），与 OFFSET/FETCH 路径（有顶层 ORDER BY）一致；
                // 包裹场景（appendRowOrder=false）行序由外层保证，嵌套派生表形态本身可再包裹，省略尾部排序
                if (appendRowOrder)
                    sqlBuilder.AppendLine($"ORDER BY {orderBy}");

                return sqlBuilder.ToString();
            }
        }

        /// <summary>
        /// 是否支持 OFFSET 和 FETCH 语句。
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        /// <returns></returns>
        private bool IsOffsetAndFetchSupported(DbServerInfo serverInfo)
        {
            // 如果没有版本信息，默认使用兼容语法
            if (serverInfo == null)
                return false;

            // 从 Oracle 12c 开始支持 OFFSET 和 FETCH NEXT（版本12.0）
            return serverInfo.MajorVersion >= 12;
        }
    }
}
