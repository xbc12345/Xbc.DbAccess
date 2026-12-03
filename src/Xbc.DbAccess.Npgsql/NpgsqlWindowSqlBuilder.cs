using System.Text;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 窗口查询语句组装方言（无状态单例，经 <see cref="NpgsqlSqlBuilder.Window"/> 挂载）。
    /// </summary>
    internal sealed class NpgsqlWindowSqlBuilder : WindowSqlBuilderBase
    {
        /// <summary>
        /// PostgreSQL 窗口查询语句组装方言实例。
        /// </summary>
        public static readonly NpgsqlWindowSqlBuilder Instance = new NpgsqlWindowSqlBuilder();

        private NpgsqlWindowSqlBuilder() : base(NpgsqlDialect.Instance)
        {
        }

        /// <summary>
        /// 构建方言特定的窗口查询语句：LIMIT/OFFSET 语法。
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句，不能包含 ORDER BY。</param>
        /// <param name="offset">跳过的行数。</param>
        /// <param name="fetch">取回的行数。</param>
        /// <param name="orderBy">ORDER BY 子句。</param>
        /// <param name="appendRowOrder">是否保证输出行序（两种模式同形：ORDER BY 决定取哪些行，省略则窗口行集不确定）。</param>
        /// <param name="serverInfo">服务器信息。</param>
        protected override string BuildWindowSqlCore(string querySql,
            int offset,
            int fetch,
            string orderBy,
            bool appendRowOrder,
            DbServerInfo serverInfo = null)
        {
            var subqueryAlias = SqlIdentifierHelper.Generate("q");
            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"SELECT * FROM (");
            sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql));
            sqlBuilder.AppendLine($") AS {subqueryAlias}");
            sqlBuilder.AppendLine($"ORDER BY {orderBy}");
            sqlBuilder.AppendLine($"LIMIT {fetch} OFFSET {offset}");
            return sqlBuilder.ToString();
        }
    }
}
