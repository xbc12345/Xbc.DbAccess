namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 数据库 SQL 构建器。
    /// <para>挂载 MySQL 的 INSERT/Upsert 与窗口查询语句组装方言，通用语句构建沿用基类。</para>
    /// </summary>
    internal sealed class MySqlSqlBuilder : SqlBuilderBase
    {
        /// <summary>
        /// MySQL 数据库 SQL 构建器实例。
        /// </summary>
        public static readonly MySqlSqlBuilder Instance = new MySqlSqlBuilder();

        /// <summary>
        /// INSERT/Upsert 语句组装协议（无状态单例）。
        /// </summary>
        public override IInsertUpsertSqlBuilder InsertUpsert => MySqlInsertUpsertSqlBuilder.Instance;

        /// <summary>
        /// 窗口查询语句组装协议（无状态单例）。
        /// </summary>
        public override IWindowSqlBuilder Window => MySqlWindowSqlBuilder.Instance;
    }
}
