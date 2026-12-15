using System.Data.Common;
using System.Text;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 投影查询执行器（单列、匿名类型/命名类型/元组多列与对象初始化器）：双起源分流——TableRef 起源无窗口态
    /// 直连组装投影 SELECT（SELECT 投影列 FROM 表 [WHERE 片段] [ORDER BY]，消除源查询派生表包裹），
    /// 文本起源与窗口态以派生表包裹源查询（SELECT 列组 FROM (查询) p_xxx）复用排序/窗口路径；
    /// 列值读取经 ProjectionMapperCore 的统一投影 mapper（单列为 1 个元素的特例），与实体赋值的转换策略一致。
    /// </summary>
    /// <typeparam name="T">投影源实体类型。</typeparam>
    /// <typeparam name="TResult">投影结果类型：单列为属性类型，多列为匿名类型、命名类型（编译器按实参绑定的构造函数）、对象初始化器（无参构造函数）或元组（ValueTuple）。</typeparam>
    internal sealed class ProjectedEntityQuery<T, TResult> : IProjectedEntityQuery<TResult> where T : class
    {
        private readonly IDbAccess dbAccess;
        private ISqlDialect sqlDialect => dbAccess.ProviderFactory.SqlDialect;
        private ISqlBuilder sqlBuilder => dbAccess.ProviderFactory.SqlBuilder;
        private readonly string originalSql;// 原始 SQL 语句（文本起源；TableRef 起源为 null）
        private readonly DbParameter[] originalParameters;// 源查询的原始查询参数
        private readonly TableRef tableRef;// 结构化单表起源（Select 源为 Set 入口查询）；null 表示文本起源
        private readonly List<(ColumnMetadata Column, bool Descending)> orderings;// 源查询的排序链
        private readonly int? skip;// 窗口跳过行数（OFFSET 语义）
        private readonly int? take;// 窗口取行数（FETCH/LIMIT 语义）
        private readonly ProjectionPlan plan;// 投影映射计划（结果形态 + 投影列 + 成员绑定，构建期已解析，列序 = 结果集列序）
        private readonly bool sourceDistinct;// Select 之前在实体查询上设置的 DISTINCT（对源查询全列去重：先去重、后取页、再投影）
        private readonly bool outputDistinct;// Select 之后调用的 DISTINCT（列集 = Select 项，外层裁剪 SELECT 前缀，作用于客户端所见行集）

        /// <summary>
        /// 以源查询的执行上下文与排序/窗口状态初始化投影执行器。
        /// </summary>
        /// <param name="dbAccess">数据库访问对象。</param>
        /// <param name="sql">原始 SQL 语句（文本起源）；TableRef 起源传 null。</param>
        /// <param name="parameters">查询参数。</param>
        /// <param name="orderings">源查询的排序链。</param>
        /// <param name="skip">窗口跳过行数；null 表示未设置。</param>
        /// <param name="take">窗口取行数；null 表示未设置。</param>
        /// <param name="plan">投影映射计划（结果形态 + 投影列组 + 成员绑定）。</param>
        /// <param name="sourceDistinct">源查询去重状态（Distinct 在 Select 之前调用，经 EntityQueryBase.Select 传入）。</param>
        /// <param name="outputDistinct">投影输出去重状态（Distinct 在 Select 之后调用）。</param>
        /// <param name="tableRef">结构化单表起源（经 EntityQueryBase.Select 传入）；null 表示文本起源。两种起源恰有其一非空。</param>
        public ProjectedEntityQuery(
            IDbAccess dbAccess,
            string sql,
            DbParameter[] parameters,
            List<(ColumnMetadata Column, bool Descending)> orderings,
            int? skip,
            int? take,
            ProjectionPlan plan,
            bool sourceDistinct = false,
            bool outputDistinct = false,
            TableRef tableRef = null)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            // 双起源互斥：文本起源携带 SQL 语句，结构化单表起源携带 TableRef，恰有其一非空
            if (tableRef == null)
                Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));
            else if (!string.IsNullOrWhiteSpace(sql))
                throw new ArgumentException("查询起源不能同时携带 SQL 文本与结构化单表起源（TableRef），请只传其一。", nameof(sql));

            Guard.ThrowIfNull(plan, nameof(plan));

            this.dbAccess = dbAccess;
            originalSql = tableRef == null ? sql : null;
            this.tableRef = tableRef;
            originalParameters = parameters ?? Array.Empty<DbParameter>();

            this.orderings = orderings != null
                ? new List<(ColumnMetadata, bool)>(orderings)
                : new List<(ColumnMetadata, bool)>();
            this.skip = skip;
            this.take = take;
            this.plan = plan;
            this.sourceDistinct = sourceDistinct;
            this.outputDistinct = outputDistinct;
        }

        /// <inheritdoc/>
        public Task<TResult> FirstAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSingleAsync(true, false, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<TResult> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSingleAsync(false, false, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<TResult> SingleAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSingleAsync(true, true, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<TResult> SingleOrDefaultAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSingleAsync(false, true, cancellationToken);
        }

        /// <summary>
        /// 执行单条投影记录读取，按参数决定空结果是否抛异常、是否检测多条。
        /// <para>排序/窗口状态存在时改写为方言窗口投影 SQL（排序 + 限量截取 + 派生表包裹）；无状态时执行全量投影 SQL 流式直读。</para>
        /// </summary>
        /// <param name="throwIfEmpty">是否在查询结果为空时抛出异常。</param>
        /// <param name="ensureSingle">是否确保查询结果仅包含一条记录。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        private async Task<TResult> ExecuteSingleAsync(bool throwIfEmpty, bool ensureSingle, CancellationToken cancellationToken)
        {
            string executedSql;

            // 校验并取窗口态：纯排序无窗口时同样走窗口构建（单条路径总要截断）
            var hasWindowState = EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            if (hasWindowState || orderings.Count > 0)
            {
                // 排序与限量截取在各方言里是一个语法单元（LIMIT/FETCH/ROW_NUMBER 均强制排序），改写后数据库走
                // top-N 计划流式中途即停，避免全量排序后逐行流出；Single 系取 2 行用于多条检测
                var fetchLimit = ensureSingle ? 2 : 1;
                var fetch = take.HasValue ? Math.Min(take.Value, fetchLimit) : (int?)fetchLimit;
                executedSql = await BuildSingleProjectionSqlAsync(fetch.Value).ConfigureAwait(false);
            }
            else
            {
                // 无排序无窗口时流式直读：无行序需保证，服务端无物化代价；截断需按方言改写 SELECT 结构
                // （TOP 1/ROWNUM 等），风险大于「提前终止扫描」的有限收益，故不截断
                executedSql = await BuildProjectionSqlAsync().ConfigureAwait(false);
            }

            return await ExecuteSingleCoreAsync(executedSql, originalParameters, throwIfEmpty, ensureSingle, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 以指定投影 SQL 执行单条记录读取（列值经投影 mapper 读取）。
        /// </summary>
        private async Task<TResult> ExecuteSingleCoreAsync(string sql, DbParameter[] parameters, bool throwIfEmpty, bool ensureSingle, CancellationToken cancellationToken)
        {
            using (var reader = await dbAccess.ExecuteReaderAsync(sql, parameters, cancellationToken).ConfigureAwait(false))
            {
                var (hasRow, value) = await ProjectionMapper.MapAsync<T, TResult>(plan, reader, cancellationToken).ConfigureAwait(false);
                if (!hasRow)
                {
                    if (throwIfEmpty)
                        throw new InvalidOperationException("查询结果不包含任何记录。");

                    return default;
                }

                if (ensureSingle && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("查询结果包含多条记录。");

                return value;
            }
        }

        /// <inheritdoc/>
        public async Task<List<TResult>> ToListAsync(CancellationToken cancellationToken = default)
        {
            // 校验并取窗口态
            EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            var executedSql = await BuildProjectionSqlAsync().ConfigureAwait(false);

            using (var reader = await dbAccess.ExecuteReaderAsync(executedSql, originalParameters, cancellationToken).ConfigureAwait(false))
            {
                // 列已在构建期解析，直接以列元数据组取映射委托，免每次执行重复解析选择器
                return await ProjectionMapper.MapListAsync<T, TResult>(plan, reader, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 去重（Select 之后调用）：对投影结果整体做 DISTINCT，最终返回给调用方的行不再重复。
        /// <para>已调用 Skip/Take 之后再调用会抛 <see cref="InvalidOperationException"/>，请改为先 Distinct 再 Skip/Take
        /// （原因同实体路径）。若 Select 之前已在实体查询上 Distinct（源全列去重），两者可叠加，语义依次生效。</para>
        /// </summary>
        public IProjectedEntityQuery<TResult> Distinct()
        {
            // 与实体路径同一守卫：窗口后的去重会被误读为页内去重，禁止
            if (skip.HasValue || take.HasValue)
                throw new InvalidOperationException("已设置窗口（Skip/Take）后不能再调用 Distinct，窗口后的去重是页内去重，存在链序歧义，请先 Distinct 再 Skip/Take（先去重、后取页）。");

            return new ProjectedEntityQuery<T, TResult>(dbAccess, originalSql, originalParameters,
                orderings, skip, take, plan, sourceDistinct, outputDistinct: true, tableRef);
        }

        /// <summary>
        /// 构建单条截断的投影 SQL：源查询经排序截取后派生表包裹投影列（仅 ExecuteSingleAsync 窗口分支调用）。
        /// </summary>
        /// <param name="fetch">截取行数，由调用方算好：Single 系 2 行（多条检测）与查询级 Take 的交集、First 系 1 行；调用前提为排序链非空（窗口态强制排序或纯排序），截断与排序是各方言的语法单元不可拆分。</param>
        private async Task<string> BuildSingleProjectionSqlAsync(int fetch)
        {
            // 内层源查询：TableRef 直连组装（sourceDistinct 直连前缀）；SqlText Prepare 后按需全列 DISTINCT 包裹
            var innerSql = BuildOriginBaseSql();

            var windowedSql = await EntityQuerySqlHelpers.BuildWindowSqlAsync(
                dbAccess,
                innerSql, skip ?? 0, fetch,
                EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect),
                appendRowOrder: false).ConfigureAwait(false);
            return WrapDerivedTable(windowedSql);
        }

        /// <summary>
        /// 构建全量投影 SQL：窗口态源查询经窗口处理后派生表包裹投影列；无窗口态 TableRef 起源直连组装
        /// 投影 SELECT、SqlText 起源派生表包裹投影列（ToListAsync 与单条无状态分支共用）。
        /// </summary>
        private async Task<string> BuildProjectionSqlAsync()
        {
            // 窗口分支（窗口态已由入口校验）：截取包在源查询内层（ROW_NUMBER 方言的排序列须在内层可见），
            // 走无行序模式（appendRowOrder=false）（ROW_NUMBER 兼容形态的尾部顶层 ORDER BY 在派生表内是语法错误），行序由包裹层追加的排序保证
            if (skip.HasValue || take.HasValue)
            {
                var windowedSql = await EntityQuerySqlHelpers.BuildWindowSqlAsync(
                    dbAccess,
                    BuildOriginBaseSql(), skip ?? 0, take.Value,
                    EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect),
                    appendRowOrder: false).ConfigureAwait(false);
                return WrapDerivedTable(windowedSql);
            }

            // 无窗口态直连投影（TableRef 且无源全列 DISTINCT）：SELECT [DISTINCT] 投影列 FROM 表 [WHERE 片段] [ORDER BY]，
            // 排序引用表列（outputDistinct 时排序列须在投影列集内，交数据库报错不守卫）
            if (tableRef != null && !sourceDistinct)
            {
                var projectionColumns = plan.Columns.Select(c => sqlDialect.QuoteIdentifier(c.ColumnName)).ToList();
                var orderBy = orderings.Count > 0 ? EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect) : null;
                return sqlBuilder.BuildSelectSql(tableRef.QuotedTableName, projectionColumns, tableRef.MergeWhereClause(), orderBy, outputDistinct);
            }

            // 派生表包裹路径：源查询 DISTINCT 化（Select 之前的 Distinct，列集 = 全列，TableRef 直连前缀 /
            // SqlText 全列 DISTINCT 包裹）后包裹投影列，排序由包裹层按排序链追加
            return WrapDerivedTable(BuildOriginBaseSql());
        }

        /// <summary>
        /// 构建窗口内层与包裹路径共用的源查询 SQL：TableRef 起源直连组装（sourceDistinct 直连前缀，片段来源于
        /// 翻译器，手写 ORDER BY 结构性不可达，无需守卫）；SqlText 走现状路径（EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy
        /// + sourceDistinct 全列 DISTINCT 包裹）。
        /// </summary>
        private string BuildOriginBaseSql()
        {
            if (tableRef != null)
                return tableRef.BuildBaseSelectSql(sqlBuilder, sourceDistinct);

            var baseSql = EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy(originalSql);
            return sourceDistinct ? EntityQuerySqlHelpers.WrapDistinctAllColumns(baseSql) : baseSql;
        }

        /// <summary>
        /// 以派生表包裹内层查询（SELECT 投影列组 FROM (内层 SQL) 别名）；投影列清单逐列方言引用（结构性防注入）。
        /// </summary>
        /// <remarks>
        /// <list type="bullet">
        /// <item><b>outputDistinct 时</b>：SELECT 前缀加 DISTINCT（Select 之后调用的 Distinct，列集 = Select 项，作用于客户端所见行集）。</item>
        /// <item><b>有查询级排序时</b>：在外层追加 ORDER BY 保证行序（窗口层 appendRowOrder=false 的行序契约在此补齐）；
        /// DISTINCT 下排序列必须在 select 列表内，排序键未投影时交数据库报错（不守卫）。</item>
        /// </list>
        /// </remarks>
        private string WrapDerivedTable(string innerSql)
        {
            var distinctPrefix = outputDistinct ? "DISTINCT " : string.Empty;
            var builder = new StringBuilder();
            builder.AppendLine($"SELECT {distinctPrefix}{string.Join(", ", plan.Columns.Select(c => sqlDialect.QuoteIdentifier(c.ColumnName)))} FROM (");
            builder.AppendLine(SqlFormatter.IndentLines(innerSql));
            builder.AppendLine($") {SqlIdentifierHelper.Generate("p")}");

            if (orderings.Count > 0)
                builder.AppendLine($"ORDER BY {EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect)}");

            return builder.ToString();
        }
    }
}
