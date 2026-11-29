namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 自增取回方言（无状态单例）：INSERT 语句自增 ID 的取回方式探测与取回 SQL 生成。
    /// <para>取回片段的列别名引用符取自同包方言单例（<see cref="SqlServerDialect.Instance"/>），与方言引用语义一致。</para>
    /// </summary>
    internal sealed class SqlServerInsertIdentityDialect : IInsertIdentityDialect
    {
        /// <summary>
        /// SQL Server 自增取回方言实例。
        /// </summary>
        public static readonly SqlServerInsertIdentityDialect Instance = new SqlServerInsertIdentityDialect();

        /// <summary>
        ///
        /// </summary>
        private SqlServerInsertIdentityDialect()
        {
        }

        /// <summary>
        /// 获取 INSERT 语句自增 ID 的取回方式：SQL Server 2005（版本 9.0）起使用 OUTPUT 子句（结果集方式），
        /// 更低的已知版本降级为 INSERT + SELECT SCOPE_IDENTITY() 两条语句。
        /// <para>版本未知时选择 OUTPUT：该路径在不支持的老版本上产生显式语法错误（立即可见）；
        /// 若保守降级则会走 SelectLastInsertId 备用路径，该路径在本框架的两条命令模式下
        /// 会静默返回 NULL（SCOPE_IDENTITY 按批隔离），危害更大。</para>
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        /// <returns>引擎版本 >= 9.0 或版本未知时返回 <see cref="InsertIdentityMode.OutputClause"/>。</returns>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
        {
            // 版本未知时选择 OUTPUT，理由见 doc 说明：两个路径的失败模式不同，应指向显式失败的一方
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return InsertIdentityMode.OutputClause;

            // 从 SQL Server 2005 开始支持 OUTPUT 子句（版本 9.0）
            return serverInfo.MajorVersion >= 9
                ? InsertIdentityMode.OutputClause
                : InsertIdentityMode.SelectLastInsertId;
        }

        /// <summary>
        /// 获取查询最后插入的自增 ID 的 SQL 语句。
        /// <para>SCOPE_IDENTITY() 按批处理（batch）隔离：INSERT 与本语句须在同一命令文本内执行才能取到值，
        /// 拆分为两条独立命令会返回 NULL。本框架中 SQL Server 2005 及以上（含版本未知）走 OUTPUT 子句路径
        /// （见 <see cref="GetInsertIdentityMode"/>），仅已知低于 9.0 的版本会走到此备用路径，
        /// 启用前须确保与 INSERT 拼接为同一批。</para>
        /// </summary>
        /// <param name="quotedColumn">自增 ID 列名。</param>
        /// <returns></returns>
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT SCOPE_IDENTITY() AS {quotedColumn}";
        }
    }
}
