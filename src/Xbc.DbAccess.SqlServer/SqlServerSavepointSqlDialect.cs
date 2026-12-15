namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 数据库保存点 SQL 方言。
    /// <para>以 SAVE TRANSACTION/ROLLBACK TRANSACTION 生成保存点语句（T-SQL 无标准 SAVEPOINT 语法），不支持显式释放保存点。</para>
    /// </summary>
    internal sealed class SqlServerSavepointSqlDialect : ISavepointSqlDialect
    {
        /// <summary>
        /// SQL Server 数据库保存点 SQL 方言实例。
        /// </summary>
        public static readonly SqlServerSavepointSqlDialect Instance = new SqlServerSavepointSqlDialect();

        /// <summary>
        /// 支持保存点。
        /// </summary>
        public bool IsSavepointSupported => true;

        /// <summary>
        /// 不支持释放保存点。
        /// <para>SQL Server 不支持 RELEASE SAVEPOINT 语句（官方 Transact-SQL 参考无此语法，
        /// 保存点仅由事务提交/回滚统一清理），返回 false。</para>
        /// <para>嵌套事务提交时框架跳过释放，保存点由事务结束统一清理。</para>
        /// </summary>
        public bool IsReleaseSavepointSupported => false;

        private SqlServerSavepointSqlDialect()
        {
        }

        /// <summary>
        /// 构建保存点 SQL 语句。
        /// </summary>
        /// <param name="savepointName">保存点名称。</param>
        public string CreateSavepoint(string savepointName)
        {
            return $"SAVE TRANSACTION {savepointName}";
        }

        /// <summary>
        /// 构建回滚保存点 SQL 语句。
        /// </summary>
        /// <param name="savepointName">保存点名称。</param>
        public string RollbackToSavepoint(string savepointName)
        {
            return $"ROLLBACK TRANSACTION {savepointName}";
        }

        /// <summary>
        /// 构建释放保存点 SQL 语句。
        /// </summary>
        /// <param name="savepointName">保存点名称。</param>
        public string ReleaseSavepoint(string savepointName)
        {
            // SQL Server 不支持 RELEASE SAVEPOINT
            throw new NotSupportedException("SQL Server 数据库不支持显式的释放保存点，保存点由事务提交或回滚统一清理。");
        }
    }
}
