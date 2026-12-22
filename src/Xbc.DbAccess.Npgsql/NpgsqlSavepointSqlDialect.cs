namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 保存点 SQL 方言。
    /// </summary>
    internal sealed class NpgsqlSavepointSqlDialect : ISavepointSqlDialect
    {
        public static readonly NpgsqlSavepointSqlDialect Instance = new NpgsqlSavepointSqlDialect();

        /// <inheritdoc />
        public bool IsSavepointSupported => true;

        /// <inheritdoc />
        public bool IsReleaseSavepointSupported => true;

        private NpgsqlSavepointSqlDialect()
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
