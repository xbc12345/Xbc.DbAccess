namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle INSERT 语句自增 ID 的取回方言。
    /// </summary>
    internal sealed class OracleInsertIdentityDialect : IInsertIdentityDialect
    {
        public static readonly OracleInsertIdentityDialect Instance = new OracleInsertIdentityDialect();

        private OracleInsertIdentityDialect()
        {
        }

        /// <inheritdoc />
        /// <remarks>Oracle 以 RETURNING INTO 输出参数单语句取回，自增 ID 由提供程序在执行后写回，不产生结果集，适用于所有受支持版本。</remarks>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
            => InsertIdentityMode.ReturningInto;

        /// <inheritdoc />
        /// <remarks>Oracle 无通用 SELECT 取自增 ID 的途径（需 RETURNING INTO 或序列 CURRVAL），
        /// 调用即抛 <see cref="NotSupportedException"/> 作为误用防御；正常路径经 RETURNING INTO 取回，不会走到本方法。</remarks>
        public string SelectLastInsertId(string quotedColumn)
        {
            throw new NotSupportedException("Oracle 提供程序不支持通过 SELECT 语句获取自增 ID：请使用 RETURNING INTO 子句，或在插入前通过序列 NEXTVAL 显式生成主键。");
        }
    }
}
