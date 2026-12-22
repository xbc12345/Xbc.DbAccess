namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 保存点 SQL 方言，T-SQL 无 SAVEPOINT 语法，以 SAVE TRANSACTION/ROLLBACK TRANSACTION 生成。
    /// </summary>
    internal sealed class SqlServerSavepointSqlDialect : ISavepointSqlDialect
    {
        public static readonly SqlServerSavepointSqlDialect Instance = new SqlServerSavepointSqlDialect();

        /// <inheritdoc />
        public bool IsSavepointSupported => true;

        /// <inheritdoc />
        /// <remarks>T-SQL 无 RELEASE SAVEPOINT 语法，保存点由事务提交/回滚统一清理；框架据此跳过释放。</remarks>
        public bool IsReleaseSavepointSupported => false;

        private SqlServerSavepointSqlDialect()
        {
        }

        /// <inheritdoc />
        public string CreateSavepoint(string savepointName)
        {
            return $"SAVE TRANSACTION {savepointName}";
        }

        /// <inheritdoc />
        public string RollbackToSavepoint(string savepointName)
        {
            return $"ROLLBACK TRANSACTION {savepointName}";
        }

        /// <inheritdoc />
        /// <remarks>框架对不支持释放的方言跳过释放调用，本方法仅作为防御实现，误用时显式失败优于静默。</remarks>
        public string ReleaseSavepoint(string savepointName)
        {
            throw new NotSupportedException("SQL Server 数据库不支持显式的释放保存点，保存点由事务提交或回滚统一清理。");
        }
    }
}
