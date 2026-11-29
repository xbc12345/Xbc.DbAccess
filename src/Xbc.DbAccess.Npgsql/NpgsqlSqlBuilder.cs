using System.Text;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 数据库 SQL 构建器。
    /// </summary>
    internal sealed class NpgsqlSqlBuilder : SqlBuilderBase
    {
        /// <summary>
        /// PostgreSQL 数据库 SQL 构建器实例。
        /// </summary>
        public static readonly NpgsqlSqlBuilder Instance = new NpgsqlSqlBuilder();

        /// <summary>
        /// INSERT/Upsert 语句组装协议（无状态单例）。
        /// </summary>
        public override IInsertUpsertSqlBuilder InsertUpsert => NpgsqlInsertUpsertSqlBuilder.Instance;

        /// <summary>
        /// 窗口查询语句组装协议（无状态单例）。
        /// </summary>
        public override IWindowSqlBuilder Window => NpgsqlWindowSqlBuilder.Instance;

        /// <summary>
        /// 
        /// </summary>
        private NpgsqlSqlBuilder()
        {
        }
    }
}
