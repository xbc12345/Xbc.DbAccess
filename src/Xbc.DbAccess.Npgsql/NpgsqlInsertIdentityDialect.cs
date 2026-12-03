namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 自增取回方言（无状态单例）：INSERT 语句自增 ID 的取回方式探测与取回 SQL 生成。
    /// <para>取回片段的列别名引用符取自同包方言单例（<see cref="NpgsqlDialect.Instance"/>），与方言引用语义一致。</para>
    /// </summary>
    internal sealed class NpgsqlInsertIdentityDialect : IInsertIdentityDialect
    {
        /// <summary>
        /// PostgreSQL 自增取回方言实例。
        /// </summary>
        public static readonly NpgsqlInsertIdentityDialect Instance = new NpgsqlInsertIdentityDialect();

        private NpgsqlInsertIdentityDialect()
        {
        }

        /// <summary>
        /// 获取 INSERT 语句自增 ID 的取回方式：PostgreSQL 使用 RETURNING 子句（结果集方式），与引擎版本无关。
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息（未使用）。</param>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
            => InsertIdentityMode.OutputClause;

        /// <summary>
        /// 获取查询最后插入的自增 ID 的 SQL 语句（lastval() 取连接级最近一次生成的自增值）。
        /// <para>PostgreSQL 的自增 ID 经 RETURNING 子句以结果集方式取回，正常不会走到本语句，保留为降级备用路径。</para>
        /// </summary>
        /// <param name="quotedColumn">自增 ID 列名。</param>
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT lastval() AS {quotedColumn}";
        }
    }
}
