namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 数据库 SQL 构建器。
    /// <para>挂载 SQLite 的 INSERT/Upsert 与窗口查询语句组装方言，通用语句构建沿用基类。</para>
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

        private SqliteSqlBuilder()
        {
        }
    }
}
