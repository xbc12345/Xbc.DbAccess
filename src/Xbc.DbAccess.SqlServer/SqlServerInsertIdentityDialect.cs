namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 自增取回方言（无状态单例），INSERT 语句自增 ID 的取回方式探测与取回 SQL 生成。
    /// <para>取回片段的列别名引用符取自同包方言单例（<see cref="SqlServerDialect.Instance"/>），与方言引用语义一致。</para>
    /// </summary>
    internal sealed class SqlServerInsertIdentityDialect : IInsertIdentityDialect
    {
        /// <summary>
        /// SQL Server 自增取回方言实例。
        /// </summary>
        public static readonly SqlServerInsertIdentityDialect Instance = new SqlServerInsertIdentityDialect();

        private SqlServerInsertIdentityDialect()
        {
        }

        /// <summary>
        /// 获取 INSERT 语句自增 ID 的取回方式，SQL Server 2005（版本 9.0）起使用 OUTPUT 子句（结果集方式），更低的已知版本降级为 INSERT + SELECT SCOPE_IDENTITY() 两条语句。
        /// </summary>
        /// <remarks>
        /// <para>版本未知时选择 OUTPUT，在不支持的老版本上产生显式语法错误（立即可见）。</para>
        /// <para>保守降级的备用路径在本框架的执行形态下会静默返回 NULL，危害更大，故版本未知时指向显式失败的一方
        /// （INSERT 参数化经 sp_executesql 子作用域执行，SCOPE_IDENTITY 仅见当前作用域，与本语句拆为两条独立命令取不到）。</para>
        /// </remarks>
        /// <param name="serverInfo">数据库服务器版本信息。</param>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
        {
            // 版本未知时选择 OUTPUT，两个路径的失败模式不同，应指向显式失败的一方
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return InsertIdentityMode.OutputClause;

            // 从 SQL Server 2005 开始支持 OUTPUT 子句（版本 9.0）
            return serverInfo.MajorVersion >= 9
                ? InsertIdentityMode.OutputClause
                : InsertIdentityMode.SelectLastInsertId;
        }

        /// <summary>
        /// 获取查询最后插入的自增 ID 的 SQL 语句。
        /// <para>参数化 INSERT 经 sp_executesql 子作用域执行，SCOPE_IDENTITY 仅见当前作用域，与本语句拆为两条独立命令必返 NULL，
        /// 须与 INSERT 拼接为同一命令文本才能取到值；实测事务与连接均不改变作用域归属。</para>
        /// <para>本框架仅已知低于 9.0 的版本（SQL Server 2000 及更早，受支持驱动的现实环境不可达）会走到本备用路径，保留仅为契约完整性。</para>
        /// </summary>
        /// <param name="quotedColumn">自增 ID 列名。</param>
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT SCOPE_IDENTITY() AS {quotedColumn}";
        }
    }
}
