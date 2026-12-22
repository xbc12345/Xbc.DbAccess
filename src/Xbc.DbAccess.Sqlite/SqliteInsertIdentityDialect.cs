namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite INSERT 语句自增 ID 的取回方言。
    /// </summary>
    internal sealed class SqliteInsertIdentityDialect : IInsertIdentityDialect
    {
        public static readonly SqliteInsertIdentityDialect Instance = new SqliteInsertIdentityDialect();

        private SqliteInsertIdentityDialect()
        {
        }

        /// <inheritdoc />
        /// <remarks>SQLite 3.35.0+ 用 RETURNING 子句；版本未知（serverInfo 为 null 或 MajorVersion 为 0）
        /// 或低于 3.35.0 时保守降级为 INSERT + SELECT LAST_INSERT_ROWID() 两条语句。</remarks>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
        {
            if (serverInfo == null || serverInfo.MajorVersion == 0)
                return InsertIdentityMode.SelectLastInsertId;

            var supportsReturning = serverInfo.MajorVersion > 3
                || (serverInfo.MajorVersion == 3 && serverInfo.MinorVersion >= 35);

            return supportsReturning
                ? InsertIdentityMode.OutputClause
                : InsertIdentityMode.SelectLastInsertId;
        }

        /// <inheritdoc />
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT LAST_INSERT_ROWID() AS {quotedColumn}";
        }
    }
}
