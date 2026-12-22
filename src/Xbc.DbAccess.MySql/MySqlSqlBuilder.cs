namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 数据库 SQL 构建器。
    /// </summary>
    internal sealed class MySqlSqlBuilder : SqlBuilderBase
    {
        public static readonly MySqlSqlBuilder Instance = new MySqlSqlBuilder();

        /// <inheritdoc />
        public override IInsertUpsertSqlBuilder InsertUpsert => MySqlInsertUpsertSqlBuilder.Instance;

        /// <inheritdoc />
        public override IWindowSqlBuilder Window => MySqlWindowSqlBuilder.Instance;

        private MySqlSqlBuilder()
        {
        }
    }
}
