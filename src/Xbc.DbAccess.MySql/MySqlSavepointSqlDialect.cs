namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 保存点 SQL 方言。
    /// </summary>
    internal sealed class MySqlSavepointSqlDialect : ISavepointSqlDialect
    {
        public static readonly MySqlSavepointSqlDialect Instance = new MySqlSavepointSqlDialect();

        /// <inheritdoc />
        public bool IsSavepointSupported => true;

        /// <inheritdoc />
        public bool IsReleaseSavepointSupported => true;

        private MySqlSavepointSqlDialect()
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
        public string ReleaseSavepoint(string savepointName)
        {
            return $"RELEASE SAVEPOINT {savepointName}";
        }
    }
}
