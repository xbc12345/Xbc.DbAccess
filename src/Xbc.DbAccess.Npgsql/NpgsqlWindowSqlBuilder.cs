using System.Text;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 窗口查询语句组装方言，LIMIT/OFFSET 语法。
    /// </summary>
    internal sealed class NpgsqlWindowSqlBuilder : WindowSqlBuilderBase
    {
        public static readonly NpgsqlWindowSqlBuilder Instance = new NpgsqlWindowSqlBuilder();

        private NpgsqlWindowSqlBuilder() : base(NpgsqlDialect.Instance)
        {
        }

        /// <inheritdoc />
        public override string BuildWindowSql(string querySql,
            int offset,
            int fetch,
            string orderBy,
            bool appendRowOrder = true,
            DbServerInfo serverInfo = null)
        {
            var subqueryAlias = SqlIdentifierHelper.Generate("q");
            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"SELECT * FROM (");
            sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql));
            sqlBuilder.AppendLine($") {subqueryAlias}");
            sqlBuilder.AppendLine($"ORDER BY {orderBy}");
            sqlBuilder.AppendLine($"LIMIT {fetch} OFFSET {offset}");
            return sqlBuilder.ToString();
        }
    }
}
