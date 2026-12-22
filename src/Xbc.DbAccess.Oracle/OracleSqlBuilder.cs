namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle SQL 构建器。
    /// </summary>
    internal sealed class OracleSqlBuilder : SqlBuilderBase
    {
        public static readonly OracleSqlBuilder Instance = new OracleSqlBuilder();

        /// <inheritdoc />
        public override IInsertUpsertSqlBuilder InsertUpsert => OracleInsertUpsertSqlBuilder.Instance;

        /// <inheritdoc />
        public override IWindowSqlBuilder Window => OracleWindowSqlBuilder.Instance;

        private OracleSqlBuilder()
        {
        }
    }
}
