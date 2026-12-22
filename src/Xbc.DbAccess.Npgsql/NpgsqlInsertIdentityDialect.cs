namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL INSERT 语句自增 ID 的取回方言。
    /// </summary>
    internal sealed class NpgsqlInsertIdentityDialect : IInsertIdentityDialect
    {
        public static readonly NpgsqlInsertIdentityDialect Instance = new NpgsqlInsertIdentityDialect();

        private NpgsqlInsertIdentityDialect()
        {
        }

        /// <inheritdoc />
        /// <remarks>PostgreSQL 使用 RETURNING 子句（结果集方式），与引擎版本无关。</remarks>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
            => InsertIdentityMode.OutputClause;

        /// <inheritdoc />
        /// <remarks>lastval() 取连接级最近一次生成的自增值；正常路径经 RETURNING 取回，不会走到本方法，保留为降级备用路径。</remarks>
        public string SelectLastInsertId(string quotedColumn)
        {
            return $"SELECT lastval() AS {quotedColumn}";
        }
    }
}
