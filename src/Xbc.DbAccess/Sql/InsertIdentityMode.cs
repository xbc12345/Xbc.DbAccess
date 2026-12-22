namespace Xbc.DbAccess
{
    /// <summary>
    /// INSERT 语句自增 ID 的取回方式，由方言按引擎能力与版本判定。
    /// </summary>
    public enum InsertIdentityMode
    {
        /// <summary>
        /// OUTPUT/RETURNING 子句返回结果集（SQL Server/PostgreSQL/SQLite），插入后以 ExecuteScalar 读取。
        /// </summary>
        OutputClause,

        /// <summary>
        /// RETURNING INTO 输出参数回传（Oracle），自增 ID 由提供程序在执行后写回输出参数，从参数值读取。
        /// </summary>
        ReturningInto,

        /// <summary>
        /// INSERT + SELECT 两条语句（MySQL 等），取回 SQL 经 <see cref="IInsertIdentityDialect.SelectLastInsertId"/> 生成。
        /// </summary>
        SelectLastInsertId
    }
}
