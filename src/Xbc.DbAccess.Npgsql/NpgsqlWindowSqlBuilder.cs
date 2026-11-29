using System.Text;
using Xbc.DbAccess.Common;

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

        /// <summary>
        ///
        /// </summary>
        private NpgsqlWindowSqlBuilder() : base(NpgsqlDialect.Instance)
        {
        }

        /// <summary>
        /// 构建方言特定的窗口查询语句（分页与 Skip/Take 共享的核心）：LIMIT/OFFSET 语法，offset 由入口换算后直传。
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句（已修剪），不得自带顶层 ORDER BY。</param>
        /// <param name="offset">跳过的行数（分页换算或 Skip 直传）。</param>
        /// <param name="fetch">取回的行数（分页为 pageSize，Skip/Take 为查询级 Take）。</param>
        /// <param name="orderBy">ORDER BY 子句。</param>
        /// <param name="appendRowOrder">是否保证输出行序；LIMIT/OFFSET 形态与该模式无关——
        /// ORDER BY 与 LIMIT/OFFSET 是窗口语义的必需单元（无排序的窗口取任意行无意义），派生表内 ORDER BY 合法。</param>
        /// <param name="serverInfo">服务器信息。</param>
        /// <returns></returns>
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
