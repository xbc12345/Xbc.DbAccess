namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 保存点 SQL 方言。
    /// </summary>
    internal sealed class SqliteSavepointSqlDialect : ISavepointSqlDialect
    {
        public static readonly SqliteSavepointSqlDialect Instance = new SqliteSavepointSqlDialect();

        /// <inheritdoc />
        public bool IsSavepointSupported => true;

        /// <inheritdoc />
        public bool IsReleaseSavepointSupported => true;

        private SqliteSavepointSqlDialect()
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
