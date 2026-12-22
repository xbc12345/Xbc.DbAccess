namespace Xbc.DbAccess.Benchmarks.Fakes
{
    /// <summary>
    /// 模拟 SQL 构建器（诊断基准不触发构建方法，仅满足提供程序工厂契约）。
    /// </summary>
    internal sealed class FakeSqlBuilder : ISqlBuilder, IInsertUpsertSqlBuilder, IWindowSqlBuilder
    {
        /// <summary>
        /// 单例实例。
        /// </summary>
        public static readonly FakeSqlBuilder Instance = new FakeSqlBuilder();

        private FakeSqlBuilder()
        {
        }

        /// <inheritdoc />
        public IInsertUpsertSqlBuilder InsertUpsert => this;

        /// <inheritdoc />
        public IWindowSqlBuilder Window => this;

        /// <inheritdoc />
        public string BuildSelectSql(string tableName,
            List<string> columns = null,
            string whereClause = null,
            string orderBy = null,
            bool distinct = false)
            => "SELECT 1";

        /// <inheritdoc />
        public string BuildInsertSql(string tableName, List<string> columns, List<string> values, string identityColumn = null, string identityParameterName = null)
            => "INSERT";

        /// <inheritdoc />
        public string BuildUpsertSql(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, string identityColumn = null)
            => "UPSERT";

        /// <inheritdoc />
        public string BuildWindowSql(string querySql,
            int skip,
            int take,
            string orderBy,
            bool appendRowOrder = true,
            DbServerInfo serverInfo = null)
            => querySql;
    }
}
