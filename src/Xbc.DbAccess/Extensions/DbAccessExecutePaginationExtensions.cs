using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供分页查询扩展方法，返回 <see cref="DbDataReader"/> 或 <see cref="DataSet"/>。
    /// </summary>
    public static class DbAccessExecutePaginationExtensions
    {
        /// <summary>
        /// 执行分页查询 SQL 语句，返回 <see cref="DbDataReader"/>。
        /// </summary>
        /// <param name="dbAccess">数据库访问接口。</param>
        /// <param name="querySql">查询 SQL 语句。</param>
        /// <param name="pageIndex">页码（从 1 开始）。</param>
        /// <param name="pageSize">每页记录数。</param>
        /// <param name="orderBy">排序字段。直接拼接进 SQL，禁止拼接用户输入，防止 SQL 注入。</param>
        /// <param name="param">参数（匿名对象、字典或 DbParameter 集合等）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public static async Task<DbDataReader> ExecuteReaderWithPaginationAsync(this IDbAccess dbAccess,
            string querySql,
            int pageIndex,
            int pageSize,
            string orderBy,
            object param = null,
            CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNullOrWhiteSpace(querySql, nameof(querySql));

            var sql = await BuildPageWindowSqlAsync(dbAccess, querySql, pageIndex, pageSize, orderBy).ConfigureAwait(false);
            var parameters = dbAccess.ConvertToDbParameters(param, ref sql);
            return await dbAccess.ExecuteReaderAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 执行分页查询 SQL 语句，返回 <see cref="DataSet"/>。
        /// </summary>
        /// <param name="dbAccess">数据库访问接口。</param>
        /// <param name="querySql">查询 SQL 语句。</param>
        /// <param name="pageIndex">页码（从 1 开始）。</param>
        /// <param name="pageSize">每页记录数。</param>
        /// <param name="orderBy">排序字段。直接拼接进 SQL，禁止拼接用户输入，防止 SQL 注入。</param>
        /// <param name="param">参数（匿名对象、字典或 DbParameter 集合等）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public static async Task<DataSet> ExecuteDataSetWithPaginationAsync(this IDbAccess dbAccess,
            string querySql,
            int pageIndex,
            int pageSize,
            string orderBy,
            object param = null,
            CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNullOrWhiteSpace(querySql, nameof(querySql));

            var sql = await BuildPageWindowSqlAsync(dbAccess, querySql, pageIndex, pageSize, orderBy).ConfigureAwait(false);
            var parameters = dbAccess.ConvertToDbParameters(param, ref sql);
            return await dbAccess.ExecuteDataSetAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 校验包裹前提与页码，换算为行窗口后交由 <see cref="IWindowSqlBuilder.BuildWindowSql"/> 构建分页 SQL。
        /// </summary>
        private static async Task<string> BuildPageWindowSqlAsync(IDbAccess dbAccess,
            string querySql,
            int pageIndex,
            int pageSize,
            string orderBy)
        {
            Guard.ThrowIfNegativeOrZero(pageIndex, nameof(pageIndex));
            Guard.ThrowIfNegativeOrZero(pageSize, nameof(pageSize));
            Guard.ThrowIfNullOrWhiteSpace(orderBy, nameof(orderBy));

            // 与实体查询同规则：内层不能包含 ORDER BY（排序由 orderBy 参数传入），顺带去尾分号与空白
            if (SqlStatementHelper.ContainsOrderByClause(querySql))
                throw new InvalidOperationException("分页查询的基础 SQL 不能包含 ORDER BY，排序请通过 orderBy 参数指定。");

            querySql = SqlFormatter.TrimSql(querySql);

            // long 计算防 int 溢出生成负数 OFFSET；超出 int.MaxValue 属无效分页参数（SQL 窗口以 int 行计数），按越界抛出
            long offset = (long)(pageIndex - 1) * pageSize;
            if (offset > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(pageIndex), $"分页参数超出范围，跳过行数 {offset} 超过 int.MaxValue。");

            var windowBuilder = dbAccess.ProviderFactory.SqlBuilder.Window;
            var serverInfo = await dbAccess.Factory.GetServerInfoAsync().ConfigureAwait(false);
            return windowBuilder.BuildWindowSql(querySql, (int)offset, pageSize, orderBy, appendRowOrder: true, serverInfo);
        }
    }
}
