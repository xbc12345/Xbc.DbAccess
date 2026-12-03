using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 窗口查询语句组装基类：入口负责参数校验，方言特定窗口语句由派生类重写 <see cref="BuildWindowSqlCore"/>。
    /// <para>默认实现按方言 <see cref="ISqlDialect.SupportsOffsetFetch"/> 探测
    /// 选择 OFFSET/FETCH 或 ROW_NUMBER 兼容语法。</para>
    /// </summary>
    internal abstract class WindowSqlBuilderBase : IWindowSqlBuilder
    {
        /// <summary>
        /// 构建窗口组装基类实例。
        /// </summary>
        /// <param name="sqlDialect">同包方言单例（默认回退路径的 OFFSET/FETCH 探测与派生类版本判定共用）。</param>
        protected WindowSqlBuilderBase(ISqlDialect sqlDialect)
        {
            SqlDialect = sqlDialect;
        }

        /// <summary>
        /// 同包方言单例。
        /// </summary>
        protected ISqlDialect SqlDialect { get; }

        /// <inheritdoc />
        public string BuildWindowSql(string querySql,
            int skip,
            int take,
            string orderBy,
            bool appendRowOrder = true,
            DbServerInfo serverInfo = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(querySql, nameof(querySql));
            Guard.ThrowIfNullOrWhiteSpace(orderBy, nameof(orderBy));

            // skip=0 合法（分页第一页的常规值）；Skip(0) 的无操作拒绝在 API 层，两层的 0 语义不同
            if (skip < 0)
                throw new ArgumentOutOfRangeException(nameof(skip), $"参数 '{nameof(skip)}' 不能为负数（实际值：{skip}）。");

            if (take < 1)
                throw new ArgumentOutOfRangeException(nameof(take), take, "窗口行数必须为正数。");

            return BuildWindowSqlCore(querySql, skip, take, orderBy, appendRowOrder, serverInfo);
        }

        /// <summary>
        /// 构建方言特定的窗口查询语句（分页与 Skip/Take 共享的核心）。
        /// <para>默认按 <see cref="ISqlDialect.SupportsOffsetFetch"/> 探测选择语法；LIMIT/OFFSET 方言应重写本方法。</para>
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句，不能包含 ORDER BY。</param>
        /// <param name="offset">跳过的行数。</param>
        /// <param name="fetch">取回的行数。</param>
        /// <param name="orderBy">ORDER BY 子句。</param>
        /// <param name="appendRowOrder">true 须兑现行序契约；false 为包裹场景，产物须可被派生表/EXISTS 安全包裹。</param>
        /// <param name="serverInfo">服务器信息。</param>
        protected virtual string BuildWindowSqlCore(string querySql,
            int offset,
            int fetch,
            string orderBy,
            bool appendRowOrder,
            DbServerInfo serverInfo = null)
        {
            if (SqlDialect.SupportsOffsetFetch(serverInfo))
                return BuildOffsetFetchWindowSql(querySql, offset, fetch, orderBy);

            return BuildRowNumberWindowSql(querySql, offset, fetch, orderBy, appendRowOrder);
        }

        /// <summary>
        /// SQL 标准 OFFSET/FETCH 窗口语句（SQL Server 2012+/Oracle 12c+）；Oracle 派生表别名不带 AS。
        /// </summary>
        private string BuildOffsetFetchWindowSql(string querySql, int offset, int fetch, string orderBy)
        {
            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine("SELECT * FROM (");
            sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql));
            sqlBuilder.AppendLine($") {SqlIdentifierHelper.Generate("q")}");
            sqlBuilder.AppendLine($"ORDER BY {orderBy}");
            sqlBuilder.AppendLine($"OFFSET {offset} ROWS");
            sqlBuilder.AppendLine($"FETCH NEXT {fetch} ROWS ONLY");
            return sqlBuilder.ToString();
        }

        /// <summary>
        /// ROW_NUMBER 兼容窗口语句（SQL Server 2008/Oracle 11g 及以下）；嵌套派生表结构可被再次包裹，
        /// <paramref name="appendRowOrder"/> 为 false 时省略尾部 ORDER BY。
        /// </summary>
        private string BuildRowNumberWindowSql(string querySql, int offset, int fetch, string orderBy, bool appendRowOrder)
        {
            // 先放宽到 long 再相加，offset 接近 int.MaxValue 时 int 域相加会回绕为负（窗口静默为空）
            long endRow = (long)offset + fetch;

            // 别名带随机段避让重名（实体列名恰为 q/rn 时）
            var innerAlias = SqlIdentifierHelper.Generate("q");
            var outerAlias = SqlIdentifierHelper.Generate("q");
            var rowNumberAlias = SqlIdentifierHelper.Generate("rn");

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine("SELECT * FROM (");
            sqlBuilder.AppendLine($"    SELECT {innerAlias}.*, ROW_NUMBER() OVER (ORDER BY {orderBy}) AS {rowNumberAlias}");
            sqlBuilder.AppendLine($"    FROM (");
            sqlBuilder.AppendLine(SqlFormatter.IndentLines(querySql, 2));
            sqlBuilder.AppendLine($"    ) AS {innerAlias}");
            sqlBuilder.AppendLine($") {outerAlias}");
            sqlBuilder.AppendLine($"WHERE {rowNumberAlias} > {offset} AND {rowNumberAlias} <= {endRow}");

            // 不显式 ORDER BY 则行序无保证（优化器不保留 ROW_NUMBER 计算序）
            if (appendRowOrder)
                sqlBuilder.AppendLine($"ORDER BY {orderBy}");

            return sqlBuilder.ToString();
        }
    }
}
