namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 构建器接口，定义构建 SQL 语句的方法（输入均为已引用名/参数占位符，纯拼接零方言依赖；
    /// INSERT/Upsert 与窗口两个组装子协议经 <see cref="InsertUpsert"/> / <see cref="Window"/> 挂载）。
    /// </summary>
    public interface ISqlBuilder
    {
        /// <summary>
        /// INSERT/Upsert 语句组装协议（组装子协议，独立无状态单例挂载，与 <see cref="ISqlDialect"/> 的子协议挂载方式相同）。
        /// 各构建器恒返回实例。
        /// </summary>
        IInsertUpsertSqlBuilder InsertUpsert { get; }

        /// <summary>
        /// 窗口查询语句组装协议（组装子协议，独立无状态单例挂载，与 <see cref="ISqlDialect"/> 的子协议挂载方式相同）。
        /// 各构建器恒返回实例。
        /// </summary>
        IWindowSqlBuilder Window { get; }

        /// <summary>
        /// 构建 SELECT 查询语句。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">列名列表，若为 null 或空列表则查询所有列。</param>
        /// <param name="whereClause">WHERE 子句。</param>
        /// <param name="orderBy">ORDER BY 子句，直接拼接进 SQL，禁止包含用户输入（防注入）。</param>
        /// <param name="distinct">是否使用 DISTINCT 关键字。</param>
        /// <returns></returns>
        string BuildSelectSql(string tableName,
            List<string> columns = null,
            string whereClause = null,
            string orderBy = null,
            bool distinct = false);
    }
}
