namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 数据库 SQL 构建器。
    /// <para>挂载 SQL Server 的 INSERT/Upsert 与窗口查询语句组装方言，通用语句构建沿用基类。</para>
    /// </summary>
    internal sealed class SqlServerSqlBuilder : SqlBuilderBase
    {
        /// <summary>
        /// SQL Server 数据库 SQL 构建器实例。
        /// </summary>
        public static readonly SqlServerSqlBuilder Instance = new SqlServerSqlBuilder();

        /// <summary>
        /// INSERT/Upsert 语句组装协议（无状态单例）。
        /// </summary>
        public override IInsertUpsertSqlBuilder InsertUpsert => SqlServerInsertUpsertSqlBuilder.Instance;

        /// <summary>
        /// 窗口查询语句组装协议（无状态单例）。
        /// </summary>
        public override IWindowSqlBuilder Window => SqlServerWindowSqlBuilder.Instance;

        private SqlServerSqlBuilder()
        {
        }
    }
}
