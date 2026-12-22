namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server INSERT 语句自增 ID 的取回方言。
    /// </summary>
    internal sealed class SqlServerInsertIdentityDialect : IInsertIdentityDialect
    {
        public static readonly SqlServerInsertIdentityDialect Instance = new SqlServerInsertIdentityDialect();

        private SqlServerInsertIdentityDialect()
        {
        }

        /// <inheritdoc />
        /// <remarks>SQL Server 2005（9.0）起用 OUTPUT 子句，更低已知版本降级为 INSERT + SELECT @@IDENTITY；
        /// 版本未知时选 OUTPUT，在不支持的老版本上产生显式语法错误（立即可见）。</remarks>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
        {
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return InsertIdentityMode.OutputClause;

            return serverInfo.MajorVersion >= 9
                ? InsertIdentityMode.OutputClause
                : InsertIdentityMode.SelectLastInsertId;
        }

        /// <inheritdoc />
        /// <remarks>@@IDENTITY 为会话级，参数化 INSERT 经 sp_executesql 子作用域执行后跨命令仍可取到
        /// （SCOPE_IDENTITY 为作用域级，跨命令必返 NULL）；已知取舍：表上触发器的旁路插入会污染返回值。
        /// 仅已知低于 9.0 的版本（2000 及更早，现实环境不可达）会走到本备用路径，保留仅为契约完整性。</remarks>
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT @@IDENTITY AS {quotedColumn}";
        }
    }
}
