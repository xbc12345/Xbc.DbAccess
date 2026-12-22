namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 数据库 SQL 构建器。
    /// </summary>
    internal sealed class SqliteSqlBuilder : SqlBuilderBase
    {
        public static readonly SqliteSqlBuilder Instance = new SqliteSqlBuilder();

        /// <inheritdoc />
        public override IInsertUpsertSqlBuilder InsertUpsert => SqliteInsertUpsertSqlBuilder.Instance;

        /// <inheritdoc />
        public override IWindowSqlBuilder Window => SqliteWindowSqlBuilder.Instance;

        private SqliteSqlBuilder()
        {
        }
    }
}
