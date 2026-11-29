using System.Text;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 数据库 SQL 构建器。
    /// </summary>
    internal sealed class SqliteSqlBuilder : SqlBuilderBase
    {
        /// <summary>
        /// SQLite 数据库 SQL 构建器实例。
        /// </summary>
        public static readonly SqliteSqlBuilder Instance = new SqliteSqlBuilder();

        /// <summary>
        /// INSERT/Upsert 语句组装协议（无状态单例）。
        /// </summary>
        public override IInsertUpsertSqlBuilder InsertUpsert => SqliteInsertUpsertSqlBuilder.Instance;

        /// <summary>
        /// 窗口查询语句组装协议（无状态单例）。
        /// </summary>
        public override IWindowSqlBuilder Window => SqliteWindowSqlBuilder.Instance;

        /// <summary>
        /// 
        /// </summary>
        private SqliteSqlBuilder()
        {
        }
    }
}
