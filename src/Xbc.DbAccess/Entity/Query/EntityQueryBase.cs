using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体查询抽象基类，封装共享的查询执行逻辑、双起源与排序链、窗口状态。
    /// <para><see cref="EntityQuery{T}"/> 和 <see cref="IncludableEntityQuery{T,TPrevious}"/> 均继承此基类。</para>
    /// <para>OrderBy/ThenBy 仅支持根实体映射列（列名经方言引用，结构性防注入）；Skip/Take 走方言窗口路径。</para>
    /// </summary>
    /// <remarks>
    /// <para>查询双起源：</para>
    /// <list type="bullet">
    /// <item><b>TableRef 结构化单表起源</b>（Set 入口，终结执行按终结形态直连组装 SQL，消除框架自产查询的冗余派生表包裹）</item>
    /// <item><b>originalSql 文本起源</b>（FromSql，维持既有派生表包裹行为）</item>
    /// </list>
    /// </remarks>
    /// <typeparam name="T">实体类型。</typeparam>
    internal abstract class EntityQueryBase<T> where T : class
    {
        protected readonly IDbAccess dbAccess;
        protected ISqlDialect sqlDialect => dbAccess.ProviderFactory.SqlDialect;
        protected IDbParameterBuilder parameterBuilder => dbAccess.ProviderFactory.ParameterBuilder;
        protected ISqlBuilder sqlBuilder => dbAccess.ProviderFactory.SqlBuilder;
        protected readonly string originalSql;// 原始 SQL 语句（文本起源，FromSql；TableRef 起源为 null）
        protected readonly DbParameter[] originalParameters;
        protected readonly TableRef tableRef;// 结构化单表起源（Set 入口：AsQuery/Where/FindAsync）；null 表示文本起源
        protected readonly EntityMetadata entityMetadata;

        // 查询级排序链与窗口状态（链式方法复制状态新建实例，构建后不再修改）
        protected readonly List<(ColumnMetadata Column, bool Descending)> orderings;
        protected readonly int? skip;// 窗口跳过行数（OFFSET 语义）
        protected readonly int? take;// 窗口取行数（FETCH/LIMIT 语义）
        protected readonly bool distinct;// 去重标记（由 Distinct() 方法设置，对查询最终返回的行去重；终结执行时按执行形态选择 SQL 组装形态）

        /// <summary>
        /// 是否包含导航属性。
        /// </summary>
        protected abstract bool HasNavigations { get; }

        /// <summary>
        /// 初始化查询执行上下文与排序/窗口状态。
        /// </summary>
        /// <param name="dbAccess">数据库访问对象。</param>
        /// <param name="sql">原始 SQL 语句（文本起源）；TableRef 起源传 null。</param>
        /// <param name="parameters">查询参数；TableRef 起源忽略，参数由起源片段按序展平。</param>
        /// <param name="orderings">查询级排序链；null 按空列表处理（无排序）。</param>
        /// <param name="skip">窗口跳过行数；null 表示未设置。</param>
        /// <param name="take">窗口取行数；null 表示未设置。</param>
        /// <param name="distinct">去重状态；false 表示未设置。</param>
        /// <param name="tableRef">结构化单表起源（Set 入口）；null 表示文本起源。两种起源恰有其一非空。</param>
        protected EntityQueryBase(IDbAccess dbAccess,
            string sql,
            DbParameter[] parameters,
            List<(ColumnMetadata Column, bool Descending)> orderings = null,
            int? skip = null,
            int? take = null,
            bool distinct = false,
            TableRef tableRef = null)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            // 双起源互斥：文本起源携带 SQL 语句，结构化单表起源携带 TableRef，恰有其一非空
            if (tableRef == null)
                Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));
            else if (!string.IsNullOrWhiteSpace(sql))
                throw new ArgumentException("查询起源不能同时携带 SQL 文本与结构化单表起源（TableRef），请只传其一。", nameof(sql));

            this.dbAccess = dbAccess;
            originalSql = tableRef == null ? sql : null;
            this.tableRef = tableRef;

            // TableRef 起源：参数由片段按序展平（与终结组装的 WHERE 占位顺序一致，下游参数分配器以之为种子防重名）；
            // 文本起源原样承载
            originalParameters = tableRef != null
                ? tableRef.FlattenParameters()
                : (parameters ?? Array.Empty<DbParameter>());

            // 浅复制排序链：链式派生传入的列表与原实例解除引用共享，从机制上杜绝跨实例写
            this.orderings = orderings != null
                ? new List<(ColumnMetadata, bool)>(orderings)
                : new List<(ColumnMetadata, bool)>();
            this.skip = skip;
            this.take = take;
            this.distinct = distinct;

            entityMetadata = EntityMetadataCache.GetMetadata(typeof(T));
        }

        #region 单行与列表终结（First / Single / ToList）
        public Task<T> FirstAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSingleAsync(true, false, cancellationToken);
        }

        public Task<T> FirstOrDefaultAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSingleAsync(false, false, cancellationToken);
        }

        public Task<T> SingleAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSingleAsync(true, true, cancellationToken);
        }

        public Task<T> SingleOrDefaultAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteSingleAsync(false, true, cancellationToken);
        }

        /// <summary>
        /// 执行单条记录查询，按参数决定空结果是否抛异常、是否检测多条。
        /// <para>排序/窗口状态存在时改写为方言窗口 SQL（排序 + 限量截取）；无状态时直接执行原 SQL 流式直读。</para>
        /// </summary>
        /// <param name="throwIfEmpty">是否在查询结果为空时抛出异常。</param>
        /// <param name="ensureSingle">是否确保查询结果仅包含一条记录。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        private async Task<T> ExecuteSingleAsync(bool throwIfEmpty, bool ensureSingle, CancellationToken cancellationToken)
        {
            string executedSql;

            // 校验并取窗口态：纯排序无窗口时同样走窗口构建（单条路径总要截断）
            var hasWindowState = EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            if (hasWindowState || orderings.Count > 0)
            {
                // DISTINCT 直连前缀进源查询（无窗口：包裹即去重；窗口态：DISTINCT 在窗口之内，先去重后取页）
                executedSql = BuildOriginBaseSql(distinct);

                // 排序与限量截取在各方言里是一个语法单元（LIMIT/FETCH/ROW_NUMBER 均强制排序），改写后数据库走
                // top-N 计划流式中途即停，避免全量排序后逐行流出；Single 系取 2 行用于多条检测
                var fetchLimit = ensureSingle ? 2 : 1;
                var fetch = take.HasValue ? Math.Min(take.Value, fetchLimit) : fetchLimit;
                executedSql = await EntityQuerySqlHelpers.BuildWindowSqlAsync(
                    dbAccess,
                    executedSql, skip ?? 0, fetch,
                    EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect),
                    appendRowOrder: true).ConfigureAwait(false);
            }
            else
            {
                // 无排序无窗口时流式直读：无行序需保证，服务端无物化代价；截断需按方言改写 SELECT 结构
                // （TOP 1/ROWNUM 等），风险大于「提前终止扫描」的有限收益，故不截断。
                // TableRef 起源直连组装（DISTINCT 直连前缀，形态与构建点 BuildSelectSql 产物一致）；
                // SqlText 起源原样执行，DISTINCT 时以全列 DISTINCT 派生表包裹（内层不得含顶层 ORDER BY，派生表行序契约）
                if (tableRef != null)
                    executedSql = tableRef.BuildBaseSelectSql(sqlBuilder, distinct);
                else
                    executedSql = distinct
                        ? EntityQuerySqlHelpers.WrapDistinctAllColumns(EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy(originalSql))
                        : originalSql;
            }

            return await ExecuteSingleCoreAsync(executedSql, originalParameters, throwIfEmpty, ensureSingle, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 构建窗口包裹等组装形态共用的内层源查询 SQL：TableRef 起源直连组装（DISTINCT 直连前缀，片段来源于翻译器，
        /// 手写 ORDER BY 结构性不可达，无需守卫）；SqlText 起源走现状路径（EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy
        /// 去尾分号与手写顶层 ORDER BY 检测 + DISTINCT 全列派生表包裹）。
        /// </summary>
        /// <param name="distinct">是否对源行集去重（TableRef 直连前缀 / SqlText 全列 DISTINCT 包裹）。</param>
        private string BuildOriginBaseSql(bool distinct)
        {
            if (tableRef != null)
                return tableRef.BuildBaseSelectSql(sqlBuilder, distinct);

            var baseSql = EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy(originalSql);
            return distinct ? EntityQuerySqlHelpers.WrapDistinctAllColumns(baseSql) : baseSql;
        }

        /// <summary>
        /// 以指定 SQL 执行单条记录查询（导航属性在连接作用域中装配）。
        /// </summary>
        private async Task<T> ExecuteSingleCoreAsync(string sql, DbParameter[] parameters, bool throwIfEmpty, bool ensureSingle, CancellationToken cancellationToken)
        {
            if (!HasNavigations)
            {
                using (var reader = await dbAccess.ExecuteReaderAsync(sql, parameters, cancellationToken).ConfigureAwait(false))
                {
                    return await ReadSingleAsync(reader, throwIfEmpty, ensureSingle, cancellationToken).ConfigureAwait(false);
                }
            }

            // 有导航属性时，在连接作用域中执行，复用同一个连接
            using (var scope = await dbAccess.BeginConnectionScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                T entity;
                using (var reader = await dbAccess.ExecuteReaderAsync(sql, parameters, cancellationToken).ConfigureAwait(false))
                {
                    entity = await ReadSingleAsync(reader, throwIfEmpty, ensureSingle, cancellationToken).ConfigureAwait(false);
                }

                // 导航装配须在 reader 释放后、作用域结束前执行：包装读取器按 manageConnection 规则处置连接
                // （无事务/作用域时随 reader 释放归还连接池），且 reader 持有期间底层连接被游标占用不能再开命令；
                // 作用域内连接由作用域持有，导航查询得以复用同一连接
                if (entity != null)
                    await PopulateNavigationsAsync(new List<T> { entity }, cancellationToken).ConfigureAwait(false);

                return entity;
            }
        }

        /// <summary>
        /// 从数据库读取单条记录。
        /// </summary>
        /// <param name="reader">数据库读取器。</param>
        /// <param name="throwIfEmpty">是否在查询结果为空时抛出异常。</param>
        /// <param name="ensureSingle">是否确保查询结果仅包含一条记录。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        private static async Task<T> ReadSingleAsync(DbDataReader reader, bool throwIfEmpty, bool ensureSingle, CancellationToken cancellationToken)
        {
            var entity = await EntityMapper.MapAsync<T>(reader, cancellationToken).ConfigureAwait(false);
            if (entity == null)
            {
                if (throwIfEmpty)
                    throw new InvalidOperationException("查询结果不包含任何记录。");

                return null;
            }

            if (ensureSingle && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("查询结果包含多条记录。");

            return entity;
        }

        /// <summary>
        /// 执行列表查询，返回全部匹配实体（排序/窗口状态在执行时应用）。
        /// </summary>
        /// <param name="cancellationToken">取消令牌。</param>
        public async Task<List<T>> ToListAsync(CancellationToken cancellationToken = default)
        {
            string executedSql;

            // 校验并取窗口态
            var hasWindowState = EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            if (hasWindowState)
            {
                // 含窗口：走方言窗口路径（窗口子查询包裹源查询；ValidateWindowState 已保证窗口态必有 Take）。
                // DISTINCT 直连前缀在窗口之内（先去重后取页；窗口态与 DISTINCT 的顺序由守卫保证）
                executedSql = BuildOriginBaseSql(distinct);

                executedSql = await EntityQuerySqlHelpers.BuildWindowSqlAsync(
                    dbAccess,
                    executedSql, skip ?? 0, take.Value,
                    EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect),
                    appendRowOrder: true).ConfigureAwait(false);
            }
            else if (orderings.Count > 0)
            {
                if (tableRef != null)
                {
                    // 纯排序（TableRef 起源）：直连组装时以 ORDER BY 参数进组装（DISTINCT 直连前缀；排序列为映射列，
                    // ⊂ 显式列集，DISTINCT 下排序列在 select 列表内恒合法）
                    executedSql = tableRef.BuildBaseSelectSql(sqlBuilder, distinct,
                        orderBy: EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect));
                }
                else
                {
                    // 纯排序（SqlText 起源）：在 SQL 末尾附加 ORDER BY（EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy 校验无手写顶层 ORDER BY
                    // 且已去尾分号/空白，直接拼接）。DISTINCT 包裹在排序层之内：DISTINCT 层以 * 暴露全列，
                    // 外层 ORDER BY 引用派生表列恒合法（Set 起源排序列 ⊂ 全列）
                    executedSql = EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy(originalSql);

                    if (distinct)
                        executedSql = EntityQuerySqlHelpers.WrapDistinctAllColumns(executedSql);

                    executedSql = executedSql + Environment.NewLine
                        + "ORDER BY " + EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect) + Environment.NewLine;
                }
            }
            else
            {
                // 无排序无窗口：TableRef 起源直连组装（DISTINCT 直连前缀，形态与构建点 BuildSelectSql 产物一致）；
                // SqlText 起源原样执行，DISTINCT 时以全列 DISTINCT 派生表包裹（内层不得含顶层 ORDER BY，派生表行序契约）
                if (tableRef != null)
                    executedSql = tableRef.BuildBaseSelectSql(sqlBuilder, distinct);
                else
                    executedSql = distinct
                        ? EntityQuerySqlHelpers.WrapDistinctAllColumns(EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy(originalSql))
                        : originalSql;
            }

            return await ExecuteListCoreAsync(executedSql, originalParameters, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 以指定 SQL 执行列表查询（导航属性在连接作用域中装配）。
        /// </summary>
        private async Task<List<T>> ExecuteListCoreAsync(string sql, DbParameter[] parameters, CancellationToken cancellationToken)
        {
            if (!HasNavigations)
            {
                using (var reader = await dbAccess.ExecuteReaderAsync(sql, parameters, cancellationToken).ConfigureAwait(false))
                {
                    return await EntityMapper.MapListAsync<T>(reader, cancellationToken).ConfigureAwait(false);
                }
            }

            using (var scope = await dbAccess.BeginConnectionScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                List<T> results;
                using (var reader = await dbAccess.ExecuteReaderAsync(sql, parameters, cancellationToken).ConfigureAwait(false))
                {
                    results = await EntityMapper.MapListAsync<T>(reader, cancellationToken).ConfigureAwait(false);
                }

                await PopulateNavigationsAsync(results, cancellationToken).ConfigureAwait(false);
                return results;
            }
        }
        #endregion

        #region 抽象方法
        /// <summary>
        /// 为实体列表装配导航属性。
        /// </summary>
        protected abstract Task PopulateNavigationsAsync(List<T> entities, CancellationToken cancellationToken);

        /// <summary>
        /// 创建携带指定排序/窗口/去重状态的派生查询实例：子类按自身形态构造（EntityQuery/IncludableEntityQuery），
        /// 状态复制的核心逻辑收敛于基类，链式方法仅做校验 + 本工厂调用。
        /// </summary>
        /// <param name="orderings">新实例的排序链。</param>
        /// <param name="skip">新实例的窗口跳过行数；null 表示未设置。</param>
        /// <param name="take">新实例的窗口取行数；null 表示未设置。</param>
        /// <param name="distinct">新实例的去重状态。</param>
        protected abstract EntityQueryBase<T> CreateDerived(List<(ColumnMetadata Column, bool Descending)> orderings, int? skip, int? take, bool distinct);
        #endregion

        #region 排序/窗口/去重
        /// <summary>
        /// OrderBy/OrderByDescending 共用核心：校验后开启新的单键排序链，构造派生实例。
        /// </summary>
        /// <typeparam name="TKey">排序键类型。</typeparam>
        /// <param name="keySelector">排序键选择器表达式。</param>
        /// <param name="descending">是否降序。</param>
        protected EntityQueryBase<T> OrderByCore<TKey>(Expression<Func<T, TKey>> keySelector, bool descending)
        {
            // 文本起源（FromSql）的查询 SQL 不得自带 ORDER BY（排序由 OrderBy/ThenBy 链指定），混用会生成非法
            // 或语义冲突的 SQL；契约由调用者保证（裸 SQL 信任边界，框架不做词法检测），
            // 违约后果：SQL Server 报语法错误，LIMIT/OFFSET 方言静默错页（内层排序被优化器忽略）；
            // TableRef 起源片段来源于翻译器，手写 ORDER BY 结构性不可达
            var column = ResolveMappedColumn(keySelector);
            return CreateDerived(new List<(ColumnMetadata, bool)> { (column, descending) }, skip, take, distinct);
        }

        /// <summary>
        /// ThenBy/ThenByDescending 共用核心：校验后在既有排序链末尾追加键，构造派生实例。
        /// </summary>
        /// <typeparam name="TKey">排序键类型。</typeparam>
        /// <param name="keySelector">排序键选择器表达式。</param>
        /// <param name="descending">是否降序。</param>
        protected EntityQueryBase<T> ThenByCore<TKey>(Expression<Func<T, TKey>> keySelector, bool descending)
        {
            // 调用前置校验：必须已有排序链起点（OrderBy/OrderByDescending）
            if (orderings.Count == 0)
                throw new InvalidOperationException("ThenBy/ThenByDescending 必须在 OrderBy/OrderByDescending 之后调用，不能作为首个排序键。");

            var column = ResolveMappedColumn(keySelector);
            var newOrderings = new List<(ColumnMetadata, bool)>(orderings.Count + 1);
            newOrderings.AddRange(orderings);
            newOrderings.Add((column, descending));
            return CreateDerived(newOrderings, skip, take, distinct);
        }

        /// <summary>
        /// Skip 共用核心：校验后设置窗口跳过行数，构造派生实例。
        /// </summary>
        /// <param name="count">跳过的行数，非负；0 合法（从第一行开始，动态分页 <c>pageSize * (page - 1)</c> 首页的常规值，翻译为 OFFSET 0）。</param>
        protected EntityQueryBase<T> SkipCore(int count)
        {
            // 调用前置校验：窗口要求稳定行序（无排序时窗口跨页/跨次执行会重复或丢行）
            if (orderings.Count == 0)
                throw new InvalidOperationException("Skip/Take 要求稳定行序，请先调用 OrderBy/OrderByDescending 设置排序后再使用窗口（Skip/Take）。");

            if (count < 0)
                throw new ArgumentOutOfRangeException(nameof(count), count, "窗口跳过行数不能为负数。");

            return CreateDerived(orderings, count, take, distinct);
        }

        /// <summary>
        /// Take 共用核心：校验后设置窗口取行数，构造派生实例。
        /// </summary>
        /// <param name="count">取回的行数，正数（Take(0) 的空窗口无实用语义，且各数据库对 0 的窗口截断行为不一）。</param>
        protected EntityQueryBase<T> TakeCore(int count)
        {
            // 调用前置校验：窗口要求稳定行序（无排序时窗口跨页/跨次执行会重复或丢行）
            if (orderings.Count == 0)
                throw new InvalidOperationException("Skip/Take 要求稳定行序，请先调用 OrderBy/OrderByDescending 设置排序后再使用窗口（Skip/Take）。");

            if (count < 1)
                throw new ArgumentOutOfRangeException(nameof(count), count, "窗口行数必须为正数。");

            return CreateDerived(orderings, skip, count, distinct);
        }

        /// <summary>
        /// Distinct 共用核心：窗口态校验后设置去重状态并返回新实例（原实例不变，重复调用结果相同）。
        /// </summary>
        protected EntityQueryBase<T> DistinctCore()
        {
            // 分页之后再去重，结果不符合直觉：EF Core 下 Skip(10).Take(5).Distinct() 是先分页再去重，
            // 每页行数不定、跨页可能重复。禁止这种写法，统一按先去重、后取页的顺序构建。
            if (skip.HasValue || take.HasValue)
                throw new InvalidOperationException("已设置窗口（Skip/Take）后不能再调用 Distinct，窗口后的去重是页内去重，存在链序歧义，请先 Distinct 再 Skip/Take（先去重、后取页）。");

            return CreateDerived(orderings, skip, take, distinct: true);
        }
        #endregion

        #region 通用方法
        /// <summary>
        /// 解析排序键/聚合列的列选择器为经过资格验证的映射列：单级成员访问校验与未映射拒绝由 <see cref="EntityMetadata.ResolveColumn"/> 执行，
        /// 列资格守卫（JSON 存储属性/并发令牌/存储变换属性拒绝，枚举映射语义确定放行）在此内联执行。
        /// </summary>
        /// <typeparam name="TKey">选择器返回类型。</typeparam>
        /// <param name="keySelector">列选择器表达式。</param>
        private ColumnMetadata ResolveMappedColumn<TKey>(Expression<Func<T, TKey>> keySelector)
        {
            var column = entityMetadata.ResolveColumn(keySelector);

            // JSON 存储属性参与比较/排序的是序列化文本而非结构化内容，显式禁止（与 WHERE 侧禁止对齐）
            if (column.IsJson)
                throw new NotSupportedException($"属性 '{column.PropertyName}' 启用了 JSON 存储（[Column(IsJson = true)]），不支持排序/聚合，参与比较/排序的是序列化文本而非结构化内容。");

            // 并发令牌由框架乐观锁专用管理（换发与乐观锁条件均在框架内部），不参与排序/聚合
            if (column.IsConcurrencyToken)
                throw new NotSupportedException($"属性 '{column.PropertyName}' 标记为并发令牌（[Column(IsConcurrencyToken = true)]），由框架乐观锁专用管理，不支持排序/聚合。");

            // 转换器守卫（JSON 已在上方拦下）：存储值序与属性值序可能不一致
            if (column.HasConverterTransform)
                throw new NotSupportedException($"属性 '{column.PropertyName}' 的存储值经转换器变换（列级或全局注册），存储值与属性值不同，不支持排序/聚合，请改用存储类型一致的属性。");

            return column;
        }
        #endregion

        #region 聚合终结（Count / Any / All / Sum / Average / Max / Min）
        /// <summary>
        /// 判断聚合终结形态能否直连组装：TableRef 起源、无窗口态且无 DISTINCT（直连形态 SELECT 聚合 FROM 表 [WHERE 片段]）；
        /// 窗口态回退包裹窗口产物（COUNT 的行集为窗口页），DISTINCT 回退子查询包裹（聚合的行集须为去重后的行集），
        /// 四种聚合终结形态的直连资格以本判定为单一来源。
        /// </summary>
        /// <param name="hasWindowState">是否处于窗口态（经 ValidateWindowState 取得）。</param>
        private bool CanBuildDirectAggregate(bool hasWindowState)
        {
            return tableRef != null && !hasWindowState && !distinct;
        }

        /// <summary>
        /// 统计查询结果行数（TableRef 起源无窗口态直连统计，其余形态经派生表包裹；窗口态统计窗口内行数）。
        /// </summary>
        public async Task<long> CountAsync(CancellationToken cancellationToken = default)
        {
            // TableRef 无窗口态直连：SELECT COUNT(*) FROM 表 [WHERE 片段]（排序链与行数无关，同现状忽略；
            // DISTINCT 时回退子查询包裹，COUNT 的行集须为去重后的行集）
            var hasWindowState = EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            string sql;
            if (CanBuildDirectAggregate(hasWindowState))
            {
                sql = tableRef.BuildBaseSelectSql(sqlBuilder, selectExpression: "COUNT(*)");
            }
            else
            {
                var innerSql = await BuildAggregateTargetSqlAsync().ConfigureAwait(false);

                // 派生表别名：SQL Server 必须有，Oracle 不允许派生表用 AS（与 SqlBuilderBase 窗口路径一致），直接跟别名
                var builder = new StringBuilder();
                builder.AppendLine("SELECT COUNT(*) FROM (");
                builder.AppendLine(SqlFormatter.IndentLines(innerSql));
                builder.AppendLine($") {SqlIdentifierHelper.Generate("q")}");
                sql = builder.ToString();
            }

            // COUNT 的结果经实体列值转换链转换（不同驱动返回 int/long/decimal 不一），框架内部不走扩展方法（param 转换层多余）
            var result = await dbAccess.ExecuteScalarAsync(sql, originalParameters, cancellationToken).ConfigureAwait(false);
            return EntityValueConverter.FromDbValue<long>(result);
        }

        /// <summary>
        /// 判断查询是否存在结果行（EXISTS 布尔化，避免驱动的布尔字面量差异）。
        /// </summary>
        public async Task<bool> AnyAsync(CancellationToken cancellationToken = default)
        {
            // TableRef 无窗口态直连：EXISTS 内嵌直连子查询（SELECT 1 FROM 表 WHERE 片段）；
            // DISTINCT 时回退子查询包裹（与 SqlText 起源同形态，EXISTS 对重复行不敏感但状态真实生效）
            var hasWindowState = EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            string sql;
            if (CanBuildDirectAggregate(hasWindowState))
            {
                var existsSubSql = tableRef.BuildBaseSelectSql(sqlBuilder, selectExpression: "1");
                var builder = new StringBuilder();
                builder.AppendLine("SELECT CASE WHEN EXISTS (");
                builder.AppendLine(SqlFormatter.IndentLines(existsSubSql));
                builder.AppendLine(") THEN 1 ELSE 0 END" + sqlDialect.ScalarSelectFromClause);
                sql = builder.ToString();
            }
            else
            {
                var innerSql = await BuildAggregateTargetSqlAsync().ConfigureAwait(false);

                // ScalarSelectFromClause：Oracle 需要 FROM DUAL，其他方言为 null/空串无影响
                var builder = new StringBuilder();
                builder.AppendLine("SELECT CASE WHEN EXISTS (");
                builder.AppendLine(SqlFormatter.IndentLines(innerSql));
                builder.AppendLine(") THEN 1 ELSE 0 END" + sqlDialect.ScalarSelectFromClause);
                sql = builder.ToString();
            }

            // CASE WHEN 的 1/0 经实体列值转换链转换（不同驱动对 CASE 表达式的返回类型不一：int/long/decimal），== 1 判真
            var result = await dbAccess.ExecuteScalarAsync(sql, originalParameters, cancellationToken).ConfigureAwait(false);
            return EntityValueConverter.FromDbValue<int>(result) == 1;
        }

        /// <summary>
        /// 判断查询结果是否所有行都满足条件（NOT EXISTS 反语义：SELECT CASE WHEN NOT EXISTS(SELECT 1 ... WHERE NOT (条件)) THEN 1 ELSE 0 END）。
        /// <para>消费链上已构建的 WHERE 与窗口状态（已设置窗口时对窗口内行判断）；空结果集返回 true（与 SQL 标准的 NOT EXISTS 语义一致）。</para>
        /// </summary>
        /// <param name="predicate">条件表达式，如 <c>x => x.Age &gt; 18</c>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>所有行都满足条件（或无行）时返回 true；存在不满足条件的行时返回 false。</returns>
        public async Task<bool> AllAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(predicate, nameof(predicate));

            // 谓词与链 WHERE 同语句共存：链参数名先预留（剥方言前缀的名称域，与翻译器一致），谓词参数自动避让
            var allocator = new ParameterNameAllocator(originalParameters, parameterBuilder.ParameterPrefix);
            var translator = new WhereClauseTranslator(entityMetadata, sqlDialect, parameterBuilder, allocator);
            var translation = translator.Translate(predicate);
            var allParameters = originalParameters.Concat(translation.Parameters).ToArray();

            // TableRef 无窗口态直连：NOT EXISTS 内嵌直连子查询，链片段与反谓词片段同 WHERE（AND 合并、各自括号包裹）；
            // DISTINCT 时回退子查询包裹（与 SqlText 起源同形态）
            var hasWindowState = EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            string sql;
            if (CanBuildDirectAggregate(hasWindowState))
            {
                var notExistsSubSql = tableRef.BuildBaseSelectSql(sqlBuilder, selectExpression: "1",
                    additionalWhereFragment: $"NOT ({translation.WhereClause})");
                var builder = new StringBuilder();
                builder.AppendLine("SELECT CASE WHEN NOT EXISTS (");
                builder.AppendLine(SqlFormatter.IndentLines(notExistsSubSql));
                builder.AppendLine(") THEN 1 ELSE 0 END" + sqlDialect.ScalarSelectFromClause);
                sql = builder.ToString();
            }
            else
            {
                var innerSql = await BuildAggregateTargetSqlAsync().ConfigureAwait(false);
                var builder = new StringBuilder();
                builder.AppendLine("SELECT CASE WHEN NOT EXISTS (");
                builder.AppendLine("    SELECT 1 FROM (");
                builder.AppendLine(SqlFormatter.IndentLines(innerSql, 2));
                builder.AppendLine($"    ) {SqlIdentifierHelper.Generate("q")}");
                builder.AppendLine($"    WHERE NOT ({translation.WhereClause})");
                builder.AppendLine(") THEN 1 ELSE 0 END" + sqlDialect.ScalarSelectFromClause);
                sql = builder.ToString();
            }

            // CASE WHEN 的 1/0 经实体列值转换链转换为 bool（非零为 true），与 AnyAsync 同链路
            var result = await dbAccess.ExecuteScalarAsync(sql, allParameters, cancellationToken).ConfigureAwait(false);
            return EntityValueConverter.FromDbValue<bool>(result);
        }

        /// <summary>
        /// 对查询结果求指定数值列的总和（SUM 包裹查询），已设置的窗口生效。
        /// <para>无匹配行时返回 null；结果统一转换为 <see cref="decimal"/>。</para>
        /// </summary>
        /// <typeparam name="TResult">选择器返回类型（列的属性类型）。</typeparam>
        /// <param name="selector">数值列选择器，如 <c>x => x.Amount</c>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>数值列总和；无匹配行时返回 null。</returns>
        public async Task<decimal?> SumAsync<TResult>(Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default)
        {
            var column = ResolveMappedColumn(selector);
            var result = await ExecuteAggregateScalarAsync(column, "SUM", cancellationToken).ConfigureAwait(false);

            // DBNull → null（无匹配行/全 NULL 值行），其余经 Convert.ToDecimal 统一（驱动返回类型不一：int/long/double/decimal）
            return result == null || result == DBNull.Value
                ? null :
                Convert.ToDecimal(result);
        }

        /// <summary>
        /// 对查询结果求指定数值列的平均值（AVG 包裹查询），已设置的窗口生效。
        /// <para>无匹配行时返回 null；NULL 值行不参与平均。列侧表达式经 <see cref="ISqlDialect.GetAverageFunction"/>
        /// 生成，避免整型列 AVG 的整数截断。</para>
        /// </summary>
        /// <typeparam name="TResult">选择器返回类型（列的属性类型）。</typeparam>
        /// <param name="selector">数值列选择器，如 <c>x => x.Amount</c>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>数值列平均值；无匹配行时返回 null。</returns>
        public async Task<decimal?> AverageAsync<TResult>(Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default)
        {
            var column = ResolveMappedColumn(selector);
            var result = await ExecuteAggregateScalarAsync(column, "AVG", cancellationToken).ConfigureAwait(false);

            // DBNull → null（无匹配行/全 NULL 值行），其余经 Convert.ToDecimal 统一（驱动返回类型不一：int/long/double/decimal）
            return result == null || result == DBNull.Value
                ? null :
                Convert.ToDecimal(result);
        }

        /// <summary>
        /// 求查询结果中指定列的最大值（MAX 包裹查询）。选择器仅支持单级映射列访问。
        /// <para>无匹配行时返回 null；NULL 值行不参与比较。结果经实体列值转换链转换，兼容不同引擎的返回类型差异。</para>
        /// </summary>
        /// <typeparam name="TResult">选择器返回类型（非可空列的属性类型）。</typeparam>
        /// <param name="selector">列选择器，如 <c>x => x.Amount</c>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>列最大值；无匹配行时返回 null。</returns>
        public async Task<TResult?> MaxAsync<TResult>(Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default) where TResult : struct
        {
            var column = ResolveMappedColumn(selector);
            var result = await ExecuteAggregateScalarAsync(column, "MAX", cancellationToken).ConfigureAwait(false);
            return ToNullable<TResult>(result);
        }

        /// <summary>
        /// 求查询结果中指定可空列的最大值。可空列重载：选择器返回类型为 <typeparamref name="TResult"/> 的可空形式。
        /// </summary>
        /// <typeparam name="TResult">选择器返回类型的基础类型（可空列属性类型对齐后的基础值类型）。</typeparam>
        /// <param name="selector">可空列选择器，如 <c>x => x.Score</c>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>列最大值；无匹配行时返回 null。</returns>
        public async Task<TResult?> MaxAsync<TResult>(Expression<Func<T, TResult?>> selector, CancellationToken cancellationToken = default) where TResult : struct
        {
            var column = ResolveMappedColumn(selector);
            var result = await ExecuteAggregateScalarAsync(column, "MAX", cancellationToken).ConfigureAwait(false);
            return ToNullable<TResult>(result);
        }

        /// <summary>
        /// 求查询结果中指定列的最小值（MIN 包裹查询）。选择器仅支持单级映射列访问。
        /// <para>无匹配行时返回 null；NULL 值行不参与比较。结果经实体列值转换链转换，兼容不同引擎的返回类型差异。</para>
        /// </summary>
        /// <typeparam name="TResult">选择器返回类型（非可空列的属性类型）。</typeparam>
        /// <param name="selector">列选择器，如 <c>x => x.Amount</c>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>列最小值；无匹配行时返回 null。</returns>
        public async Task<TResult?> MinAsync<TResult>(Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default) where TResult : struct
        {
            var column = ResolveMappedColumn(selector);
            var result = await ExecuteAggregateScalarAsync(column, "MIN", cancellationToken).ConfigureAwait(false);
            return ToNullable<TResult>(result);
        }

        /// <summary>
        /// 求查询结果中指定可空列的最小值。可空列重载：选择器返回类型为 <typeparamref name="TResult"/> 的可空形式。
        /// </summary>
        /// <typeparam name="TResult">选择器返回类型的基础类型（可空列属性类型对齐后的基础值类型）。</typeparam>
        /// <param name="selector">可空列选择器，如 <c>x => x.Score</c>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>列最小值；无匹配行时返回 null。</returns>
        public async Task<TResult?> MinAsync<TResult>(Expression<Func<T, TResult?>> selector, CancellationToken cancellationToken = default) where TResult : struct
        {
            var column = ResolveMappedColumn(selector);
            var result = await ExecuteAggregateScalarAsync(column, "MIN", cancellationToken).ConfigureAwait(false);
            return ToNullable<TResult>(result);
        }

        /// <summary>
        /// 执行标量聚合（TableRef 起源无窗口态直连 SELECT 聚合 FROM 表 [WHERE 片段]，其余形态经派生表包裹引用别名），
        /// 返回第一行第一列的原始值（可能为 DBNull）。
        /// </summary>
        /// <param name="column">聚合目标列元数据。</param>
        /// <param name="aggregateFunction">聚合函数名（SUM/AVG/MAX/MIN），由调用方拼接，列名经方言引用，无用户输入。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>聚合结果的原始值；无匹配行时为 <see cref="DBNull.Value"/>。</returns>
        private async Task<object> ExecuteAggregateScalarAsync(ColumnMetadata column, string aggregateFunction, CancellationToken cancellationToken)
        {
            var quotedColumn = sqlDialect.QuoteIdentifier(column.ColumnName);

            // AVG 走方言表达式（其余聚合直接拼接函数名）：SQL Server 对整型列 AVG 返回整型（截断小数），
            // 方言层以 CAST 到 DECIMAL 保住真均值（如 AVG(CAST(col AS DECIMAL(38,6)))）；其余方言整型 AVG 自带高精度，默认实现原样返回

            // TableRef 无窗口态直连：SELECT 聚合(列) FROM 表 [WHERE 片段]，AVG 方言表达式无别名前缀；
            // DISTINCT 时回退子查询包裹（聚合的行集须为去重后的行集）
            var hasWindowState = EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            string sql;
            if (CanBuildDirectAggregate(hasWindowState))
            {
                var aggregateExpression = aggregateFunction == "AVG"
                    ? sqlDialect.GetAverageFunction(quotedColumn)
                    : $"{aggregateFunction}({quotedColumn})";
                sql = tableRef.BuildBaseSelectSql(sqlBuilder, selectExpression: aggregateExpression);
            }
            else
            {
                var innerSql = await BuildAggregateTargetSqlAsync().ConfigureAwait(false);

                // 别名带随机段，避免与查询 SQL 中已有别名/列名重名
                var queryAlias = SqlIdentifierHelper.Generate("q");
                var aggregateExpression = aggregateFunction == "AVG"
                    ? sqlDialect.GetAverageFunction($"{queryAlias}.{quotedColumn}")
                    : $"{aggregateFunction}({queryAlias}.{quotedColumn})";

                var builder = new StringBuilder();
                builder.AppendLine($"SELECT {aggregateExpression} FROM (");
                builder.AppendLine(SqlFormatter.IndentLines(innerSql));
                builder.AppendLine($") {queryAlias}");
                sql = builder.ToString();
            }

            return await dbAccess.ExecuteScalarAsync(sql, originalParameters, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 构建聚合目标 SQL：窗口状态时为窗口行集（统计窗口内行，窗口状态先经终结端校验）；否则为原始查询。
        /// <para>DISTINCT 状态在聚合终结形态以子查询包裹生效：无窗口态为去重后的源行集
        /// （SELECT COUNT(*) FROM (SELECT DISTINCT …) 别名，与 EF Core <c>Distinct().Count()</c> 一致）；
        /// 窗口态 DISTINCT 内层在窗口之内（先去重后取页），与列表终结对同一链给出一致的行集
        /// （ToListAsync 返回去重页，CountAsync 即统计该页行数）。</para>
        /// </summary>
        private async Task<string> BuildAggregateTargetSqlAsync()
        {
            var hasWindowState = EntityQuerySqlHelpers.ValidateWindowState(orderings, skip, take);
            if (hasWindowState)
            {
                // DISTINCT 内层在窗口之内（先去重后取页）；走无行序模式（appendRowOrder=false）：聚合与行序无关，
                // 且 ROW_NUMBER 兼容形态的尾部顶层 ORDER BY 在派生表/COUNT 包裹内是 SQL Server 语法错误（Msg 1033）；
                // 排序仅参与窗口内行的 ROW_NUMBER 计算
                var executedSql = BuildOriginBaseSql(distinct);

                return await EntityQuerySqlHelpers.BuildWindowSqlAsync(
                    dbAccess,
                    executedSql, skip ?? 0, take.Value,
                    EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect),
                    appendRowOrder: false).ConfigureAwait(false);
            }

            // 无窗口态有意忽略排序链：聚合结果只由行集决定（COUNT/SUM/EXISTS 与行序无关），应用排序只是无意义的全量排序成本；
            // 排序链在此方法里唯一的存在意义是窗口分支的窗口成员定义（OFFSET/ROW_NUMBER 语义定义在有序序列上），
            // 该路径已由 ValidateWindowState 的「窗口必有排序」强制保证非空。
            // TableRef 起源直连组装（DISTINCT 直连前缀）；SqlText 起源 Prepare 后按需全列 DISTINCT 包裹
            return BuildOriginBaseSql(distinct);
        }

        /// <summary>
        /// 将聚合结果转换为可空值类型 TResult：DBNull/null 返回 null，其余经实体列值转换链转换（与读取路径的列值转换一致），
        /// 兼容不同驱动对 MAX/MIN 的返回类型差异。
        /// </summary>
        /// <typeparam name="TResult">目标基础值类型（选择器签名中的可空形式的基础类型）。</typeparam>
        /// <param name="result">聚合原始结果。</param>
        private static TResult? ToNullable<TResult>(object result) where TResult : struct
        {
            if (result == null || result == DBNull.Value)
                return null;

            return (TResult?)EntityValueConverter.FromDbValue(result, typeof(TResult));
        }
        #endregion

        #region Select 投影
        /// <summary>
        /// 投影：将查询结果投影为映射列的值（单列成员访问，或多列的匿名类型、命名类型、对象初始化器、元组）。
        /// </summary>
        /// <typeparam name="TResult">投影结果类型：单列为属性类型，多列为匿名类型、命名类型（编译器按实参绑定的构造函数）、对象初始化器（无参构造函数）或元组（ValueTuple）。</typeparam>
        /// <param name="selector">映射列选择器表达式。</param>
        /// <returns>投影查询对象。</returns>
        public IProjectedEntityQuery<TResult> Select<TResult>(Expression<Func<T, TResult>> selector)
        {
            Guard.ThrowIfNull(selector, nameof(selector));

            if (HasNavigations)
                throw new InvalidOperationException("投影（Select）与 Include 互斥：投影结果为非实体类型，无法装配导航属性。");

            var plan = ResolveProjectionPlan(selector);

            // Distinct 在 Select 之前调用：此时投影尚未发生，DISTINCT 作用于源查询全列（先去重、后取页、再投影），
            // 状态随 Select 传入投影执行器（区别于 Select 之后 Distinct 的投影列去重）；
            // 起源随 Select 传入（TableRef 起源的投影终结形态直连组装）
            return new ProjectedEntityQuery<T, TResult>(dbAccess, originalSql, originalParameters,
                orderings, skip, take, plan, sourceDistinct: distinct, tableRef: tableRef);
        }

        /// <summary>
        /// 解析投影选择器为列组与成员绑定。
        /// </summary>
        /// <remarks>
        /// <para>支持的形态：</para>
        /// <list type="bullet">
        /// <item><b>单级映射列</b> → 单列（经 <see cref="EntityMetadata.ResolveColumn"/> 统一解析，未映射/导航/计算表达式由其拒绝）。</item>
        /// <item><b>匿名类型</b>（<c>x => new {{ ... }}</c>）→ 按序多列（构造器位置映射）。</item>
        /// <item><b>命名类型</b>（<c>x => new Dto(x.A, x.B)</c>）→ 实参序多列（编译器按实参类型绑定的构造函数位置映射，多构造重载时由编译器按实参类型选定其一）。</item>
        /// <item><b>对象初始化器</b>（<c>x => new Dto {{ M1 = x.A, M2 = x.B }}</c>）→ 绑定序多列（无参构造函数 + 按成员名赋值，要求目标成员可写）。</item>
        /// <item><b>元组</b>（<c>x => ValueTuple.Create(x.A, x.B)</c>）→ 按序多列（构造器位置映射；元组字面量在表达式树中不可编译（CS8143），仅支持 Create 调用形态且无元素名）。</item>
        /// </list>
        /// <para>映射形态识别与共同守卫（带参构造函数 + 初始化器混合形态、非简单赋值绑定）由 <see cref="MemberMappingParser"/> 单点执行。</para>
        /// <para>剩余校验（抛 <see cref="NotSupportedException"/>）：空形态（零配对）、带参构造函数的归属/参数数不符（手工构建的表达式树）、重复绑定同一成员、绑定到只读成员、绑定右侧非映射列（由 <see cref="EntityMetadata.ResolveColumn"/> 拒绝）。</para>
        /// </remarks>
        /// <param name="selector">投影选择器表达式。</param>
        /// <returns>投影映射计划（结果形态 + 投影列组 + 成员绑定，列序 = 结果集列序）。</returns>
        private ProjectionPlan ResolveProjectionPlan<TResult>(Expression<Func<T, TResult>> selector)
        {
            var body = selector.Body.StripConversions();
            var kind = MemberMappingParser.TryParse(body, out var mappings);

            // 非映射形态为单列投影（成员访问等），走统一的列选择器解析：
            // 未映射成员、导航属性与计算表达式由 ResolveColumn 以对应的异常类型与消息拒绝
            if (kind == MemberMappingKind.None)
                return ProjectionPlan.Scalar(entityMetadata.ResolveColumn(selector));

            if (mappings.Count == 0)
                throw new NotSupportedException("投影表达式未包含任何列，初始化器、匿名类型或元组至少需要一列。");

            // 元组的 TRest 嵌套守卫：8 元素即 ValueTuple<T1..T7, TRest>，构造第 8 参为嵌套 ValueTuple 而非元素，位置装配无法承载，构建期即拒绝
            if (kind == MemberMappingKind.Tuple && TypeHelper.IsOverLengthValueTuple(typeof(TResult)))
                throw new NotSupportedException("暂不支持 8 元素及以上的元组投影（TRest 嵌套构造），请使用 7 元素以内的元组或匿名类型。");

            var columns = new ColumnMetadata[mappings.Count];
            if (kind == MemberMappingKind.AnonymousType || kind == MemberMappingKind.Tuple)
            {
                // 匿名类型与元组：位置映射，成员名不参与映射（匿名类型由编译器保证属性名唯一且只读，经构造函数赋值；
                // 元组无元素名可提取，经构造函数位置赋值，消费端按位置或解构语义访问）。
                // 构造函数统一在此捕获固化进计划（匿名：编译器绑定的 NewExpression.Constructor；
                // 元组 Create 形态是方法调用、树中无 ConstructorInfo，反射取唯一公共构造函数（TRest 守卫已排除 8 元嵌套形态））
                ConstructorInfo constructor;
                if (body is NewExpression newExpression)
                {
                    constructor = newExpression.Constructor;
                }
                else
                {
                    var constructors = typeof(TResult).GetConstructors();
                    if (constructors.Length != 1)
                        throw new NotSupportedException($"元组类型 '{typeof(TResult)}' 必须恰有一个公共构造函数（按构造函数形参位置映射列）。");

                    constructor = constructors[0];
                }

                for (var i = 0; i < mappings.Count; i++)
                {
                    // 匿名类型形态在此丢弃成员名（名字不承载映射信息，属性序 = 构造函数形参序）；元组形态为 null 占位，本无名字可丢
                    var (_, valueExpression) = mappings[i];
                    columns[i] = entityMetadata.ResolveColumn(Expression.Lambda(valueExpression, selector.Parameters[0]));
                }

                return ProjectionPlan.Positional(columns, constructor);
            }

            if (kind == MemberMappingKind.NamedTypeConstructor)
            {
                // 命名类型：编译器按实参类型绑定的构造函数（多构造重载时由 Roslyn 按实参类型选定其一），按构造函数形参位置映射列，
                // 成员名恒 null 不参与映射（构造函数实参不携带成员名，位置即映射，与元组形态一致）
                var constructor = ((NewExpression)body).Constructor;

                // 构造函数须归属结果类型自身：newobj 按 DeclaringType 精确创建实例，基类构造无法产出 TResult 实例满足 lambda 返回契约；
                // 编译器绑定（x => new TResult(...)）恒满足，手工构建表达式树绑定基类/无关类型构造在构建期即拒绝
                if (constructor.DeclaringType != typeof(TResult))
                    throw new NotSupportedException($"投影构造函数声明类型 '{constructor.DeclaringType}' 与结果类型 '{typeof(TResult)}' 不一致，构造函数须归属结果类型自身。");

                for (var i = 0; i < mappings.Count; i++)
                {
                    var (_, valueExpression) = mappings[i];
                    columns[i] = entityMetadata.ResolveColumn(Expression.Lambda(valueExpression, selector.Parameters[0]));
                }

                return ProjectionPlan.Positional(columns, constructor);
            }
            else
            {
                // 对象初始化器：成员是解析目标（绑定序 = 列序），须可写且不可重复绑定；
                // 解析产物（MemberInfo）固化进 plan，mapper 直接绑定（解析规则单点在 ReflectionHelper.ResolveWritableMember）
                var members = new MemberInfo[mappings.Count];
                var boundMembers = new HashSet<string>(StringComparer.Ordinal);

                for (var i = 0; i < mappings.Count; i++)
                {
                    var (memberName, valueExpression) = mappings[i];

                    // 绑定目标必须是 TResult 的可写公共属性/字段：mapper 以计划携带的无参构造函数实例化后按成员赋值填充
                    var member = ReflectionHelper.ResolveWritableMember(typeof(TResult), memberName);
                    if (member == null)
                        throw new NotSupportedException($"成员 '{memberName}' 不是投影结果类型 '{typeof(TResult)}' 的可写公共属性或字段，无法用于投影赋值。");

                    if (!boundMembers.Add(memberName))
                        throw new NotSupportedException($"投影表达式对成员 '{memberName}' 重复赋值。");

                    // 右侧是实体成员子表达式（非 Lambda），包成单参 Lambda 走统一的列选择器解析
                    columns[i] = entityMetadata.ResolveColumn(Expression.Lambda(valueExpression, selector.Parameters[0]));
                    members[i] = member;
                }

                return ProjectionPlan.MemberBinding(columns, members, typeof(TResult));
            }
        }
        #endregion

        #region keyset 分页
        /// <summary>
        /// keyset 分页：按键集排序返回游标之后的下一页（排序方向上的后续行）。
        /// <para>键集与方向即查询级排序链（OrderBy/ThenBy），须先设置排序；最后一个键应为唯一列（如主键），否则同键行可能跨页丢失或重复。</para>
        /// <para>键集条件以展开的 OR 链生成，全方言可移植；与 Skip/Take 窗口互斥（游标定位与 offset 是两种行定位方式）。</para>
        /// </summary>
        /// <param name="cursor">游标实体（上一页最后一条），null 表示从第一页开始。</param>
        /// <param name="pageSize">页大小，必须为正数。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>游标之后（按键集排序）的下一页实体列表；无更多行时为空列表。</returns>
        public Task<List<T>> KeysetAfterAsync(T cursor, int pageSize, CancellationToken cancellationToken = default)
        {
            return KeysetPaginateAsync(cursor, pageSize, before: false, cancellationToken);
        }

        /// <summary>
        /// keyset 分页：按键集排序返回游标之前的上一页（排序方向上的前导行），结果按键集排序方向输出。
        /// <para>上一页以全部键方向翻转的 ORDER BY + 行数限制实现，取回后内存反转为正向顺序。</para>
        /// </summary>
        /// <param name="cursor">游标实体（下一页第一条），不能为 null（第一页请使用 <see cref="KeysetAfterAsync"/>）。</param>
        /// <param name="pageSize">页大小，必须为正数。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>游标之前（按键集排序）紧邻的一页实体列表，按键集排序方向输出；无更多行时为空列表。</returns>
        public Task<List<T>> KeysetBeforeAsync(T cursor, int pageSize, CancellationToken cancellationToken = default)
        {
            return KeysetPaginateAsync(cursor, pageSize, before: true, cancellationToken);
        }

        /// <summary>
        /// keyset 分页核心：校验排序链、窗口互斥与键列守卫；游标存在时以派生表包裹附加键集条件，
        /// 再经窗口路径（skip=0、take=pageSize）截取行页；Before 方向按翻转序取页后内存反转。
        /// </summary>
        private async Task<List<T>> KeysetPaginateAsync(T cursor, int pageSize, bool before, CancellationToken cancellationToken)
        {
            if (pageSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, "页大小必须为正数。");

            if (orderings.Count == 0)
                throw new InvalidOperationException("keyset 分页要求先设置排序（OrderBy/ThenBy）作为键集。");

            // 可空键列构建期拒绝：键集条件的行值比较（=/>/<）对 NULL 行恒 UNKNOWN，该行无法被任何键分支匹配，
            // 而 ORDER BY 的 NULL 位置方言相关（NULLS FIRST/LAST），数据含 NULL 行时翻页静默丢行（无丢无重承诺被打破）；
            // Nullable 值类型是显式可空声明，显式失败优于静默丢行（与游标 null 值拒绝同一立场）；
            // 引用类型列无可靠可空信号不作拒绝，依赖数据自身非空
            for (var i = 0; i < orderings.Count; i++)
            {
                if (orderings[i].Column.UnderlyingType != null)
                    throw new InvalidOperationException(
                        $"keyset 分页的排序键 '{orderings[i].Column.PropertyName}' 是可空类型（{orderings[i].Column.PropertyType}），键集条件的行值比较对 NULL 行恒 UNKNOWN，数据含 NULL 行时翻页会静默丢行，请使用非空列作键集。");
            }

            if (skip.HasValue || take.HasValue)
                throw new InvalidOperationException("keyset 分页与 Skip/Take 窗口互斥，不能同时使用。");

            if (before && cursor == null)
                throw new ArgumentNullException(nameof(cursor), "向前翻页需要游标实体定位取页起点，第一页请使用 KeysetAfterAsync（游标为 null 表示从第一页开始）。");

            // 游标键列的存储变换（JSON/令牌/转换器）已在排序键解析端统一拒绝；枚举名称字符串放行：
            // 游标参数经 CreateParameter 与存储值同域，行序（名称字母序）与游标比较序一致，翻页自洽

            // 键集条件构建（两起源共用）：键参数名预留链上已有参数名（剥方言前缀的名称域，避免与 WHERE 谓词参数重名）
            string keysetClause = null;
            DbParameter[] keysetParameters = null;

            if (cursor != null)
            {
                var allocator = new ParameterNameAllocator(originalParameters, parameterBuilder.ParameterPrefix);
                keysetParameters = new DbParameter[orderings.Count];
                var clause = new StringBuilder();

                for (int i = 0; i < orderings.Count; i++)
                {
                    var column = orderings[i].Column;
                    var rawValue = column.GetValue(cursor);

                    if (rawValue == null)
                        throw new ArgumentException($"游标实体的键列 '{column.PropertyName}' 值为 null，keyset 分页要求键列为非空列。", nameof(cursor));

                    keysetParameters[i] = column.CreateParameterForProperty(parameterBuilder, allocator, rawValue);

                    if (i > 0)
                        clause.Append(" OR ");

                    clause.Append('(');

                    for (int j = 0; j < i; j++)
                    {
                        if (j > 0)
                            clause.Append(" AND ");

                        clause.Append(sqlDialect.QuoteIdentifier(orderings[j].Column.ColumnName))
                              .Append(" = ")
                              .Append(keysetParameters[j].ParameterName);
                    }

                    if (i > 0)
                        clause.Append(" AND ");

                    // 比较方向与 ORDER BY 同源：升序键向后翻页为 >（降序键为 <），Before 方向取反。
                    // orderings 存降序标记，与 BuildOrderClause 的翻转参数（Descending != flipDescending）成对偶
                    var useGreaterThan = orderings[i].Descending == before;
                    clause.Append(sqlDialect.QuoteIdentifier(column.ColumnName))
                          .Append(useGreaterThan ? " > " : " < ")
                          .Append(keysetParameters[i].ParameterName);
                    clause.Append(')');
                }

                keysetClause = clause.ToString();
            }

            string innerSql;
            DbParameter[] allParameters;

            if (tableRef != null)
            {
                // TableRef 起源：键集条件作为追加片段并入 WHERE（消除键集派生表包裹；片段与追加片段各自括号包裹，
                // OR 链优先级不受合并破坏），窗口路径照常。DISTINCT 直连前缀（先去重再键集定位：重复行会虚增
                // OFFSET 行数，导致翻页漂移；键集条件行值自比较，过滤先后与去重先后等价）。
                // 参数：片段参数在前、键集参数在后，与合并后 WHERE 的占位顺序一致
                innerSql = tableRef.BuildBaseSelectSql(sqlBuilder, distinct, additionalWhereFragment: keysetClause);
                allParameters = keysetParameters != null
                    ? originalParameters.Concat(keysetParameters).ToArray()
                    : originalParameters;
            }
            else
            {
                innerSql = EntityQuerySqlHelpers.EnsureBaseSqlNoOrderBy(originalSql);

                // DISTINCT 时先去重再键集定位：重复行会虚增 OFFSET 行数，导致翻页漂移
                // DISTINCT 层以 * 暴露全列，键集条件与窗口排序对派生表列的引用恒合法
                if (distinct)
                    innerSql = EntityQuerySqlHelpers.WrapDistinctAllColumns(innerSql);

                allParameters = originalParameters;

                if (keysetClause != null)
                {
                    // 合并基础参数与键集参数
                    allParameters = originalParameters.Concat(keysetParameters).ToArray();

                    // 谓词已翻译进基础 SQL 的 WHERE，键集条件经派生表包裹附加（Oracle 派生表别名不允许 AS，
                    // 闭合括号独占一行防内嵌 SQL 尾部行注释；内嵌 SQL 经 IndentLines 与包裹层树状对齐）
                    var keysetBuilder = new StringBuilder();
                    keysetBuilder.AppendLine("SELECT * FROM (");
                    keysetBuilder.AppendLine(SqlFormatter.IndentLines(innerSql));
                    keysetBuilder.AppendLine($") {SqlIdentifierHelper.Generate("k")} WHERE {keysetClause}");
                    innerSql = keysetBuilder.ToString();
                }
            }

            var executedSql = await EntityQuerySqlHelpers.BuildWindowSqlAsync(
                dbAccess,
                innerSql, 0, pageSize,
                EntityQuerySqlHelpers.BuildOrderClause(orderings, sqlDialect, before),
                appendRowOrder: true).ConfigureAwait(false);
            var results = await ExecuteListCoreAsync(executedSql, allParameters, cancellationToken).ConfigureAwait(false);

            // Before 方向：SQL 按翻转序取的是从游标往远处数的一页，反转后即紧邻游标的正向顺序
            if (before)
                results.Reverse();

            return results;
        }
        #endregion
    }
}
