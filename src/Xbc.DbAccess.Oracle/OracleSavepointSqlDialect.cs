namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 保存点 SQL 方言。
    /// </summary>
    internal sealed class OracleSavepointSqlDialect : ISavepointSqlDialect
    {
        public static readonly OracleSavepointSqlDialect Instance = new OracleSavepointSqlDialect();

        /// <inheritdoc />
        public bool IsSavepointSupported => true;

        /// <inheritdoc />
        /// <remarks>Oracle 无 RELEASE SAVEPOINT 语法，执行即 ORA-00900；保存点由事务提交/回滚统一清理，框架据此跳过释放。</remarks>
        public bool IsReleaseSavepointSupported => false;

        private OracleSavepointSqlDialect()
        {
        }

        /// <inheritdoc />
        public string CreateSavepoint(string savepointName)
        {
            return $"SAVEPOINT {savepointName}";
        }

        /// <inheritdoc />
        public string RollbackToSavepoint(string savepointName)
        {
            return $"ROLLBACK TO SAVEPOINT {savepointName}";
        }

        /// <inheritdoc />
        /// <remarks>框架对不支持释放的方言跳过释放调用，本方法仅作为防御实现，误用时显式失败优于静默。</remarks>
        public string ReleaseSavepoint(string savepointName)
        {
            throw new NotSupportedException("Oracle 数据库不支持显式的释放保存点，保存点由事务提交或回滚统一清理。");
        }
    }
}
