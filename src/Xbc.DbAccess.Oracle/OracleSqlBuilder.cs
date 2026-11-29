namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle SQL 构建器：派生表别名禁用 AS（直接跟别名）等 Oracle 语法约束的组装。
    /// </summary>
    internal sealed class OracleSqlBuilder : SqlBuilderBase
    {
        /// <summary>
        /// Oracle SQL 构建器实例。
        /// </summary>
        public static readonly OracleSqlBuilder Instance = new OracleSqlBuilder();

        /// <summary>
        /// INSERT/Upsert 语句组装协议（无状态单例）。
        /// </summary>
        public override IInsertUpsertSqlBuilder InsertUpsert => OracleInsertUpsertSqlBuilder.Instance;

        /// <summary>
        /// 窗口查询语句组装协议（无状态单例）。
        /// </summary>
        public override IWindowSqlBuilder Window => OracleWindowSqlBuilder.Instance;

        private OracleSqlBuilder()
        {
        }
    }
}
