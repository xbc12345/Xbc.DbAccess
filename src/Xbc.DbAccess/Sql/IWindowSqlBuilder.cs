namespace Xbc.DbAccess
{
    /// <summary>
    /// 窗口查询语句组装器。
    /// </summary>
    internal interface IWindowSqlBuilder
    {
        /// <summary>
        /// 构建行窗口截取语句（OFFSET/FETCH 语义）。
        /// <para><paramref name="appendRowOrder"/> 为 true 时为终结查询，输出行序等于 orderBy 序；
        /// false 为包裹场景，不保证输出行序，产物可被派生表/EXISTS 安全包裹（无顶层 ORDER BY）。</para>
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句，不能包含 ORDER BY。</param>
        /// <param name="offset">跳过的行数。</param>
        /// <param name="fetch">取回的行数。</param>
        /// <param name="orderBy">ORDER BY 子句。</param>
        /// <param name="appendRowOrder">是否保证输出行序，默认值为 true。</param>
        /// <param name="serverInfo">服务器信息。</param>
        string BuildWindowSql(
            string querySql,
            int offset,
            int fetch,
            string orderBy,
            bool appendRowOrder = true,
            DbServerInfo serverInfo = null);
    }
}
