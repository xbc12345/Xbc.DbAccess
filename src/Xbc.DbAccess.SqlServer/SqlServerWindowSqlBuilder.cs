using System.Text;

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

        private SqlServerWindowSqlBuilder() : base(SqlServerDialect.Instance)
        {
        }

        /// <summary>
        /// 构建方言特定的窗口查询语句（分页与 Skip/Take 共享的核心）：
        /// SQL Server 2012+ 用 OFFSET/FETCH，2008 及以下用 ROW_NUMBER 兼容语法。
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句，不能包含 ORDER BY。</param>
        /// <param name="offset">跳过的行数。</param>
        /// <param name="fetch">取回的行数。</param>
        /// <param name="orderBy">ORDER BY 子句。</param>
        /// <param name="appendRowOrder">是否保证输出行序。</param>
        /// <param name="serverInfo">服务器信息。</param>
        protected override string BuildWindowSqlCore(string querySql,
            int offset,
            int fetch,
            string orderBy,
            bool appendRowOrder,
            DbServerInfo serverInfo = null)
        {
            if (IsOffsetAndFetchSupported(serverInfo))
            {
                // ORDER BY 是 OFFSET/FETCH 的语法必需成分，两种行序模式同形（派生表内合法）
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
                // 嵌套派生表结构，可被聚合/投影再包裹
                // 先放宽到 long 再相加，offset 接近 int.MaxValue 时 int 域相加会回绕为负（窗口静默为空）
                long endRow = (long)offset + fetch;

                // 别名带随机段避让重名（实体列名恰为 q/rn 时）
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

                // 行序必须等于排序键序：过滤后不显式 ORDER BY 则行序无保证（优化器不保留 ROW_NUMBER 计算序）；
                // 包裹场景行序由外层保证，省略尾部排序
                if (appendRowOrder)
                    rowNumberBuilder.AppendLine($"ORDER BY {orderBy}");

                return rowNumberBuilder.ToString();
            }
        }

        /// <summary>
        /// SQL Server 2012（版本 11.0）起支持 OFFSET/FETCH；版本信息缺失时返回 false，降级为 ROW_NUMBER 兼容语法。
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        private static bool IsOffsetAndFetchSupported(DbServerInfo serverInfo)
        {
            if (serverInfo == null)
                return false;

            return serverInfo.MajorVersion >= 11;
        }
    }
}
