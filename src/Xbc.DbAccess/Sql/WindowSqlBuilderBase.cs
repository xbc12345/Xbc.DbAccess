using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 窗口查询语句组装基类，默认按方言 <see cref="ISqlDialect.SupportsOffsetFetch"/> 探测选择语法，方言特有语法重写 <see cref="BuildWindowSql"/>。
    /// </summary>
    internal abstract class WindowSqlBuilderBase : IWindowSqlBuilder
    {
        protected readonly ISqlDialect sqlDialect;

        protected WindowSqlBuilderBase(ISqlDialect sqlDialect)
        {
            this.sqlDialect = sqlDialect;
        }

        /// <inheritdoc />
        public virtual string BuildWindowSql(
            string querySql,
            int offset,
            int fetch,
            string orderBy,
            bool appendRowOrder = true,
            DbServerInfo serverInfo = null)
        {
            if (sqlDialect.SupportsOffsetFetch(serverInfo))
                return BuildOffsetFetchWindowSql(querySql, offset, fetch, orderBy);

            return BuildRowNumberWindowSql(querySql, offset, fetch, orderBy, appendRowOrder);
        }

        /// <summary>
        /// SQL 标准 OFFSET/FETCH 窗口语句（SQL Server 2012+/Oracle 12c+）。
        /// </summary>
        private string BuildOffsetFetchWindowSql(string querySql, int offset, int fetch, string orderBy)
        {
            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine("SELECT * FROM (");
            sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql));
            sqlBuilder.AppendLine($") {SqlIdentifierHelper.Generate("q")}");
            sqlBuilder.AppendLine($"ORDER BY {orderBy}");
            sqlBuilder.AppendLine($"OFFSET {offset} ROWS");
            sqlBuilder.AppendLine($"FETCH NEXT {fetch} ROWS ONLY");
            return sqlBuilder.ToString();
        }

        /// <summary>
        /// ROW_NUMBER 兼容窗口语句（SQL Server 2008/Oracle 11g 及以下）；嵌套派生表结构可被再次包裹，
        /// <paramref name="appendRowOrder"/> 为 false 时省略尾部 ORDER BY。
        /// </summary>
        private string BuildRowNumberWindowSql(string querySql, int offset, int fetch, string orderBy, bool appendRowOrder)
        {
            // 别名带随机段避让重名（实体列名恰为 q/rn 时）
            var innerAlias = SqlIdentifierHelper.Generate("q");
            var outerAlias = SqlIdentifierHelper.Generate("q");
            var rowNumberAlias = SqlIdentifierHelper.Generate("rn");
            int endRow = offset + fetch;

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine("SELECT * FROM (");
            sqlBuilder.AppendLine($"    SELECT {innerAlias}.*, ROW_NUMBER() OVER (ORDER BY {orderBy}) AS {rowNumberAlias}");
            sqlBuilder.AppendLine($"    FROM (");
            sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql, 2));
            sqlBuilder.AppendLine($"    ) {innerAlias}");
            sqlBuilder.AppendLine($") {outerAlias}");
            sqlBuilder.AppendLine($"WHERE {rowNumberAlias} > {offset} AND {rowNumberAlias} <= {endRow}");

            // 不显式 ORDER BY 则行序无保证（优化器不保留 ROW_NUMBER 计算序）
            if (appendRowOrder)
                sqlBuilder.AppendLine($"ORDER BY {orderBy}");

            return sqlBuilder.ToString();
        }
    }
}
