using System.Text;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 窗口查询语句组装方言（无状态单例，经 <see cref="SqlServerSqlBuilder.Window"/> 挂载）。
    /// </summary>
    internal sealed class SqlServerWindowSqlBuilder : WindowSqlBuilderBase
    {
        /// <summary>
        /// SQL Server 窗口查询语句组装方言实例。
        /// </summary>
        public static readonly SqlServerWindowSqlBuilder Instance = new SqlServerWindowSqlBuilder();

        /// <summary>
        ///
        /// </summary>
        private SqlServerWindowSqlBuilder() : base(SqlServerDialect.Instance)
        {
        }

        /// <summary>
        /// 构建方言特定的窗口查询语句（分页与 Skip/Take 共享的核心）：
        /// SQL Server 2012+ 用 OFFSET/FETCH，2008 及以下用 ROW_NUMBER 兼容形态。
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
                // 对于 SQL Server 2012 及以上版本，使用 OFFSET 和 FETCH NEXT 实现分页；
                // ORDER BY 是 OFFSET/FETCH 的语法必需成分，行序契约与包裹场景同形（派生表内合法）
                var subqueryAlias = SqlIdentifierHelper.Generate("q");
                var sqlBuilder = new StringBuilder();
                sqlBuilder.AppendLine($"SELECT * FROM (");
                sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql));
                sqlBuilder.AppendLine($") AS {subqueryAlias}");
                sqlBuilder.AppendLine($"ORDER BY {orderBy}");
                sqlBuilder.AppendLine($"OFFSET {offset} ROWS");
                sqlBuilder.AppendLine($"FETCH NEXT {fetch} ROWS ONLY");
                return sqlBuilder.ToString();
            }
            else
            {
                // 2008 及以下使用 ROW_NUMBER() 方法：嵌套派生表形态，可被聚合/投影再包裹
                long endRow = offset + fetch;// 计算结束行号

                // 别名带随机段防撞：实体列名恰为 q/rn 时固定别名会与派生表列名重复
                string innerAlias = SqlIdentifierHelper.Generate("q");
                string outerAlias = SqlIdentifierHelper.Generate("q");
                string rowNumberAlias = SqlIdentifierHelper.Generate("rn");

                var rowNumberBuilder = new StringBuilder();
                rowNumberBuilder.AppendLine("SELECT * FROM (");
                rowNumberBuilder.AppendLine($"    SELECT {innerAlias}.*, ROW_NUMBER() OVER (ORDER BY {orderBy}) AS {rowNumberAlias}");
                rowNumberBuilder.AppendLine($"    FROM (");
                rowNumberBuilder.AppendLine(SqlFormatter.IndentLines(querySql, 2));
                rowNumberBuilder.AppendLine($"    ) AS {innerAlias}");
                rowNumberBuilder.AppendLine($") {outerAlias}");
                rowNumberBuilder.AppendLine($"WHERE {rowNumberAlias} > {offset} AND {rowNumberAlias} <= {endRow}");

                // 顶层排序契约：行序必须等于排序键序——过滤后的行集若不显式 ORDER BY，行序在 SQL 语义上
                // 不保证（优化器无契约保留 ROW_NUMBER 的计算序），与 OFFSET/FETCH 路径（有顶层 ORDER BY）一致；
                // 包裹场景（appendRowOrder=false）行序由外层保证，省略尾部排序
                if (appendRowOrder)
                    rowNumberBuilder.AppendLine($"ORDER BY {orderBy}");

                return rowNumberBuilder.ToString();
            }
        }

        /// <summary>
        /// 是否支持 OFFSET 和 FETCH 语句。
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        /// <returns></returns>
        private static bool IsOffsetAndFetchSupported(DbServerInfo serverInfo)
        {
            // 如果没有版本信息，默认使用兼容语法
            if (serverInfo == null)
                return false;

            // 从 SQL Server 2012 开始支持 OFFSET 和 FETCH NEXT（版本 11.0）
            return serverInfo.MajorVersion >= 11;
        }
    }
}
