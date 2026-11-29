namespace Xbc.DbAccess.Benchmarks.Fakes
{
    /// <summary>
    /// 模拟自增取回方言（诊断基准不触发这些方法，仅满足方言属性契约）。
    /// </summary>
    public sealed class FakeInsertIdentityDialect : IInsertIdentityDialect
    {
        /// <summary>
        /// 单例实例。
        /// </summary>
        public static readonly FakeInsertIdentityDialect Instance = new FakeInsertIdentityDialect();

        private FakeInsertIdentityDialect()
        {
        }

        /// <inheritdoc />
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo) => InsertIdentityMode.SelectLastInsertId;

        /// <inheritdoc />
        public string SelectLastInsertId(string quotedColumn) => "SELECT LAST_INSERT_ROWID()";
    }
}
