namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 数据库 SQL 构建器。
    /// </summary>
    internal sealed class NpgsqlSqlBuilder : SqlBuilderBase
    {
        public static readonly NpgsqlSqlBuilder Instance = new NpgsqlSqlBuilder();

        /// <inheritdoc />
        public override IInsertUpsertSqlBuilder InsertUpsert => NpgsqlInsertUpsertSqlBuilder.Instance;

        /// <inheritdoc />
        public override IWindowSqlBuilder Window => NpgsqlWindowSqlBuilder.Instance;

        private NpgsqlSqlBuilder()
        {
        }
    }
}
