namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 数据库保存点 SQL 方言。
    /// </summary>
    internal sealed class NpgsqlSavepointSqlDialect : ISavepointSqlDialect
    {
        /// <summary>
        /// PostgreSQL 数据库保存点 SQL 方言实例。
        /// </summary>
        public static readonly NpgsqlSavepointSqlDialect Instance = new NpgsqlSavepointSqlDialect();

        /// <summary>
        /// 是否支持保存点。
        /// </summary>
        public bool IsSavepointSupported => true;

        /// <summary>
        /// 是否支持释放保存点。
        /// </summary>
        public bool IsReleaseSavepointSupported => true;

        private NpgsqlSavepointSqlDialect()
        {
        }

        /// <summary>
        /// 构建保存点 SQL 语句。
        /// </summary>
        /// <param name="savepointName">保存点名称。</param>
        public string CreateSavepoint(string savepointName)
        {
            return $"SAVEPOINT {savepointName}";
        }

        /// <summary>
        /// 构建回滚保存点 SQL 语句。
        /// </summary>
        /// <param name="savepointName">保存点名称。</param>
        public string RollbackToSavepoint(string savepointName)
        {
            return $"ROLLBACK TO SAVEPOINT {savepointName}";
        }

        /// <summary>
        /// 构建释放保存点 SQL 语句。
        /// </summary>
        /// <param name="savepointName">保存点名称。</param>
        public string ReleaseSavepoint(string savepointName)
        {
            return $"RELEASE SAVEPOINT {savepointName}";
        }
    }
}
