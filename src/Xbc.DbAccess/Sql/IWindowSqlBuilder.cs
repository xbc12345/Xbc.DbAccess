namespace Xbc.DbAccess
{
    /// <summary>
    /// 窗口查询语句组装协议（组装子协议，独立无状态单例，经 <see cref="ISqlBuilder.Window"/> 挂载）。
    /// </summary>
    public interface IWindowSqlBuilder
    {
        /// <summary>
        /// 构建窗口查询语句（OFFSET/FETCH 语义的行窗口截取）：分页调用方自行换算页码为 offset（skip = (pageIndex - 1) * pageSize）。
        /// <para>行序契约由 <paramref name="appendRowOrder"/> 表达：true 为终结查询，输出行序等于 orderBy 序。</para>
        /// <para>false 供聚合与投影等包裹场景，窗口行集相同但不保证输出行序（由包裹方的外层排序保证），
        /// 实现保证派生表/EXISTS 子查询内无裸 ORDER BY（SQL Server 语法约束）。</para>
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句，不得自带顶层 ORDER BY（排序统一由 orderBy 参数传入；首尾空白与尾部分号由实现修剪）。</param>
        /// <param name="skip">跳过的行数（offset），非负；0 表示从第一行开始。</param>
        /// <param name="take">取回的行数（fetch），正数；单独 OFFSET（无取行数）在方言间不可移植，API 层已保证 Skip 必配 Take。</param>
        /// <param name="orderBy">ORDER BY 子句，直接拼接进 SQL，禁止包含用户输入（防注入）。</param>
        /// <param name="appendRowOrder">是否保证输出行序：true（默认，终结查询）兑现行序契约；false（包裹场景）不保证输出行序。</param>
        /// <param name="serverInfo">服务器信息。</param>
        /// <returns></returns>
        string BuildWindowSql(string querySql,
            int skip,
            int take,
            string orderBy,
            bool appendRowOrder = true,
            DbServerInfo serverInfo = null);
    }
}
