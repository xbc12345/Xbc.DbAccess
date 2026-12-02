using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 窗口查询语句组装基类（组装子协议，经 <see cref="ISqlBuilder.Window"/> 挂载，独立无状态单例）。
    /// </summary>
    /// <remarks>
    /// <para>入口负责参数校验与 SQL 修剪，方言特定窗口形态由派生类重写 <see cref="BuildWindowSqlCore"/>。</para>
    /// <para>基类默认实现按方言 <see cref="ISqlDialect.SupportsOffsetFetch"/> 探测选择 OFFSET/FETCH 标准形态
    /// 或 ROW_NUMBER 兼容形态（未重写方言的回退路径）。</para>
    /// <para>与 INSERT/Upsert 组装不同，本协议的默认回退路径需要方言探测（serverInfo 版本判定），
    /// 基类以构造注入持有方言引用；重写 Core 的方言单例同样注入同包方言（依赖指向叶子，无环）。</para>
    /// </remarks>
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

        /// <summary>
        /// 构建窗口查询语句（OFFSET/FETCH 语义的行窗口截取）：校验参数后交由 <see cref="BuildWindowSqlCore"/> 生成方言特定 SQL。
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句，不得自带顶层 ORDER BY（排序统一由 orderBy 参数传入）。</param>
        /// <param name="skip">窗口起点行号（OFFSET），非负；0 表示从第一行开始（分页第一页的常规值，SQL 语义合法）。</param>
        /// <param name="take">取回的行数（fetch），正数；0 的空窗口无实用语义，单独 OFFSET 在方言间不可移植（API 层已保证 Skip 必配 Take）。</param>
        /// <param name="orderBy">ORDER BY 子句，直接拼接进 SQL，禁止包含用户输入（防注入）。</param>
        /// <param name="appendRowOrder">是否保证输出行序：true 为终结查询，false 供聚合与投影等包裹场景。</param>
        /// <param name="serverInfo">服务器信息。</param>
        public string BuildWindowSql(string querySql,
            int skip,
            int take,
            string orderBy,
            bool appendRowOrder = true,
            DbServerInfo serverInfo = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(querySql, nameof(querySql));
            Guard.ThrowIfNullOrWhiteSpace(orderBy, nameof(orderBy));

            // skip=0 合法（窗口起点，分页第一页的常规值）；Skip(0) 的无操作拒绝在 API 层（SkipCore），两层的 0 语义不同
            if (skip < 0)
                throw new ArgumentOutOfRangeException(nameof(skip), $"参数 '{nameof(skip)}' 不能为负数（实际值：{skip}）。");

            if (take < 1)
                throw new ArgumentOutOfRangeException(nameof(take), take, "窗口行数必须为正数。");

            querySql = SqlFormatter.TrimSql(querySql);
            return BuildWindowSqlCore(querySql, skip, take, orderBy, appendRowOrder, serverInfo);
        }

        /// <summary>
        /// 构建方言特定的窗口查询语句（分页与 Skip/Take 共享的核心）。
        /// <para>默认按 <see cref="ISqlDialect.SupportsOffsetFetch"/> 选择 OFFSET/FETCH 或 ROW_NUMBER 兼容语法；
        /// 使用 LIMIT/OFFSET 的方言（MySQL/PostgreSQL/SQLite）应重写本方法（其形态与行序模式无关，见 <paramref name="appendRowOrder"/>）。</para>
        /// <para><paramref name="querySql"/> 不得自带顶层 ORDER BY，否则与本方法的排序冲突。</para>
        /// </summary>
        /// <param name="querySql">原始查询 SQL 语句（已修剪），不得自带顶层 ORDER BY。</param>
        /// <param name="offset">跳过的行数（分页换算或 Skip 直传）。</param>
        /// <param name="fetch">取回的行数（分页为 pageSize，Skip/Take 为查询级 Take）。</param>
        /// <param name="orderBy">ORDER BY 子句，直接拼接进 SQL，禁止包含用户输入（防注入）。</param>
        /// <param name="appendRowOrder">是否保证输出行序：true 时实现须兑现行序契约（如追加尾部 ORDER BY）；false 为包裹场景，
        /// 实现须保证产物可被派生表/EXISTS 安全包裹（如 SQL Server 的 CTE 形态不可包裹，应回退嵌套形态）。</param>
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
        /// SQL 标准 OFFSET/FETCH 窗口形态（SQL Server 2012+/Oracle 12c+）；Oracle 的派生表别名不允许 AS，直接跟别名。
        /// ORDER BY 为 OFFSET/FETCH 的语法必需成分，在派生表内合法。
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
        /// ROW_NUMBER 兼容窗口形态（SQL Server 2008/Oracle 11g 及以下，及未重写窗口构建的方言）。
        /// 嵌套派生表结构可被再次包裹；<paramref name="appendRowOrder"/> 为 false 时省略尾部 ORDER BY（包裹场景行序由外层保证）。
        /// </summary>
        private string BuildRowNumberWindowSql(string querySql, int offset, int fetch, string orderBy, bool appendRowOrder)
        {
            // 先放宽到 long 再相加，offset 接近 int.MaxValue 时 int 域相加会回绕为负（窗口静默为空）
            long endRow = (long)offset + fetch;// 计算结束行号

            // 别名带随机段避让重名：实体列名恰为 q/rn 时固定别名会与派生表列名重复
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

            // 过滤后的行集不显式 ORDER BY 则行序无保证（优化器不保证保留 ROW_NUMBER 的计算序），须与 LIMIT/OFFSET 路径一致
            if (appendRowOrder)
                sqlBuilder.AppendLine($"ORDER BY {orderBy}");

            return sqlBuilder.ToString();
        }
    }
}
