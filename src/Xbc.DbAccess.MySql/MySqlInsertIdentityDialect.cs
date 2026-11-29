namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 自增取回方言（无状态单例）：INSERT 语句自增 ID 的取回方式探测与取回 SQL 生成。
    /// <para>取回片段的列别名引用符取自同包方言单例（<see cref="MySqlDialect.Instance"/>），与方言引用语义一致。</para>
    /// </summary>
    internal sealed class MySqlInsertIdentityDialect : IInsertIdentityDialect
    {
        /// <summary>
        /// MySQL 自增取回方言实例。
        /// </summary>
        public static readonly MySqlInsertIdentityDialect Instance = new MySqlInsertIdentityDialect();

        /// <summary>
        ///
        /// </summary>
        private MySqlInsertIdentityDialect()
        {
        }

        /// <summary>
        /// 获取 INSERT 语句自增 ID 的取回方式：MySQL 不支持 OUTPUT/RETURNING 子句，
        /// 自增 ID 由 INSERT + SELECT LAST_INSERT_ID() 两条语句取回。
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息（未使用）。</param>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
            => InsertIdentityMode.SelectLastInsertId;

        /// <summary>
        /// 获取查询最后插入的自增 ID 的 SQL 语句。
        /// </summary>
        /// <param name="quotedColumn">自增 ID 列名。</param>
        /// <returns></returns>
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT LAST_INSERT_ID() AS {quotedColumn}";
        }
    }
}
