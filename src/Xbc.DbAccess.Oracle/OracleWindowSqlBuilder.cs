using System.Text;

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

        private OracleWindowSqlBuilder() : base(OracleDialect.Instance)
        {
        }

        /// <summary>
        /// 构建方言特定的窗口查询语句（分页与 Skip/Take 共享的核心）：
        /// Oracle 12c+ 用 OFFSET/FETCH，11g 及以下用 ROWNUM 兼容语法。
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
                // Oracle 的内联视图（派生表）别名不允许使用 AS 关键字，直接跟别名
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
                // 先放宽到 long 再相加，offset 接近 int.MaxValue 时 int 域相加会回绕为负（窗口静默为空）
                long endRow = (long)offset + fetch;

                // 别名带随机段避让重名（Oracle 未引用别名折叠为大写，实体列名恰为 t/rn 时会撞 ORA-00918）
                var innerAlias = SqlIdentifierHelper.Generate("t");
                var rowNumberAlias = SqlIdentifierHelper.Generate("rn");

                var sqlBuilder = new StringBuilder();
                sqlBuilder.AppendLine("SELECT * FROM (");
                sqlBuilder.AppendLine($"    SELECT {innerAlias}.*, ROWNUM AS {rowNumberAlias} FROM (");

                sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql, 2));
                sqlBuilder.AppendLine($"        ORDER BY {orderBy}");
                sqlBuilder.AppendLine($"    ) {innerAlias}");
                sqlBuilder.AppendLine($"    WHERE ROWNUM <= {endRow}");
                sqlBuilder.AppendLine($") WHERE {rowNumberAlias} > {offset}");

                // 最外层不显式 ORDER BY 则行序无保证（ROWNUM 分配序无输出序契约）；
                // 包裹场景行序由外层保证，省略尾部排序
                if (appendRowOrder)
                    sqlBuilder.AppendLine($"ORDER BY {orderBy}");

                return sqlBuilder.ToString();
            }
        }

        /// <summary>
        /// Oracle 12c（版本 12.0）起支持 OFFSET/FETCH；版本信息缺失时返回 false，降级为 ROWNUM 兼容语法。
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        private bool IsOffsetAndFetchSupported(DbServerInfo serverInfo)
        {
            if (serverInfo == null)
                return false;

            return serverInfo.MajorVersion >= 12;
        }
    }
}
