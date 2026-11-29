namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 自增取回方言（无状态单例）：INSERT 语句自增 ID 的取回方式探测与取回 SQL 生成。
    /// <para>取回片段的列别名引用符取自同包方言单例（<see cref="SqliteDialect.Instance"/>），与方言引用语义一致。</para>
    /// </summary>
    internal sealed class SqliteInsertIdentityDialect : IInsertIdentityDialect
    {
        /// <summary>
        /// SQLite 自增取回方言实例。
        /// </summary>
        public static readonly SqliteInsertIdentityDialect Instance = new SqliteInsertIdentityDialect();

        /// <summary>
        ///
        /// </summary>
        private SqliteInsertIdentityDialect()
        {
        }

        /// <summary>
        /// 获取 INSERT 语句自增 ID 的取回方式：SQLite 3.35.0 起使用 RETURNING 子句（结果集方式）。
        /// <para>版本不满足、未知（serverInfo 为 null）或探测失败（MajorVersion 为 0）时，
        /// 保守降级为 INSERT + SELECT last_insert_rowid() 两条语句。</para>
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        /// <returns>引擎版本 >= 3.35.0 时返回 <see cref="InsertIdentityMode.OutputClause"/>。</returns>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
        {
            // 版本未知（null 或未解析，SQLite 现实版本均为 3.x，MajorVersion 为 0 即探测失败）时保守降级
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return InsertIdentityMode.SelectLastInsertId;

            var supportsReturning = serverInfo.MajorVersion > 3
                || (serverInfo.MajorVersion == 3 && serverInfo.MinorVersion >= 35);

            return supportsReturning
                ? InsertIdentityMode.OutputClause
                : InsertIdentityMode.SelectLastInsertId;
        }

        /// <summary>
        /// 获取查询最后插入的自增 ID 的 SQL 语句。
        /// </summary>
        /// <param name="quotedColumn">自增 ID 列名。</param>
        /// <returns></returns>
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT LAST_INSERT_ROWID() AS {quotedColumn}";
        }
    }
}
