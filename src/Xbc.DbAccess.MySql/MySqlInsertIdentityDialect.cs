namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL INSERT 语句自增 ID 的取回方言。
    /// </summary>
    internal sealed class MySqlInsertIdentityDialect : IInsertIdentityDialect
    {
        public static readonly MySqlInsertIdentityDialect Instance = new MySqlInsertIdentityDialect();

        private MySqlInsertIdentityDialect()
        {
        }

        /// <inheritdoc />
        /// <remarks>MySQL 不支持 OUTPUT/RETURNING 子句，恒为 INSERT + SELECT LAST_INSERT_ID() 两条语句取回，与版本无关。</remarks>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
            => InsertIdentityMode.SelectLastInsertId;

        /// <inheritdoc />
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT LAST_INSERT_ID() AS {quotedColumn}";
        }
    }
}
