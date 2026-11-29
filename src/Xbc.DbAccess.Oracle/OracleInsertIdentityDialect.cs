namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 自增取回方言（无状态单例）：INSERT 语句自增 ID 的取回方式探测与取回 SQL 生成。
    /// </summary>
    internal sealed class OracleInsertIdentityDialect : IInsertIdentityDialect
    {
        /// <summary>
        /// Oracle 自增取回方言实例。
        /// </summary>
        public static readonly OracleInsertIdentityDialect Instance = new OracleInsertIdentityDialect();

        /// <summary>
        ///
        /// </summary>
        private OracleInsertIdentityDialect()
        {
        }

        /// <summary>
        /// 获取 INSERT 语句自增 ID 的取回方式：Oracle 使用 RETURNING INTO 输出参数方式。
        /// <para>Oracle 的自增列（12c IDENTITY 或序列填充列）可通过 <c>RETURNING "Id" INTO :out_Id</c> 单语句取回：
        /// 自增 ID 由提供程序在执行后写回输出参数，不产生结果集。RETURNING INTO 适用于所有受支持版本。</para>
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息（未使用）。</param>
        public InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo)
            => InsertIdentityMode.ReturningInto;

        /// <summary>
        /// 获取查询最后插入的自增 ID 的 SQL 语句。
        /// <para>Oracle 不支持通过通用 SELECT 语句获取自增 ID（需 RETURNING INTO 子句或序列 CURRVAL），
        /// 调用即抛出 <see cref="NotSupportedException"/>，避免生成必然执行失败的占位 SQL。</para>
        /// <para>插入路径已按 <see cref="GetInsertIdentityMode"/> 自动使用 RETURNING INTO 输出参数取回，
        /// 正常不会走到此方法，异常仅作为误用路径的防御。</para>
        /// </summary>
        /// <param name="quotedColumn">自增 ID 列别名。</param>
        /// <exception cref="NotSupportedException">Oracle 不支持通过 SELECT 语句获取自增 ID。</exception>
        public string SelectLastInsertId(string quotedColumn)
        {
            throw new NotSupportedException("Oracle 提供程序不支持通过 SELECT 语句获取自增 ID：请使用 RETURNING INTO 子句，或在插入前通过序列 NEXTVAL 显式生成主键。");
        }
    }
}
