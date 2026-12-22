namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 数据库 SQL 构建器。
    /// </summary>
    internal sealed class SqlServerSqlBuilder : SqlBuilderBase
    {
        public static readonly SqlServerSqlBuilder Instance = new SqlServerSqlBuilder();

        /// <inheritdoc />
        public override IInsertUpsertSqlBuilder InsertUpsert => SqlServerInsertUpsertSqlBuilder.Instance;

        /// <inheritdoc />
        public override IWindowSqlBuilder Window => SqlServerWindowSqlBuilder.Instance;

        private SqlServerSqlBuilder()
        {
        }
    }
}
