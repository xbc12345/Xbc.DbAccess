using System.Text;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体查询共享辅助：终结执行前的窗口状态校验、排序子句生成、方言窗口 SQL 构建与全列 DISTINCT 包裹，供查询基类、投影执行器与 keyset 分页共用。
    /// </summary>
    internal static class EntityQuerySqlHelpers
    {
        /// <summary>
        /// 去除基础 SQL 尾部分号与空白（<see cref="SqlFormatter.TrimSql"/>）。
        /// <para>契约（调用者保证，框架不做词法检测）：基础 SQL 不得包含顶层 ORDER BY——派生表包裹/DISTINCT 包裹/排序追加的前提，
        /// 排序由 OrderBy/ThenBy 排序链传入；违约后果：SQL Server 报语法错误，LIMIT/OFFSET 方言静默错页。</para>
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        internal static string EnsureBaseSqlNoOrderBy(string sql)
        {
            return SqlFormatter.TrimSql(sql);
        }

        /// <summary>
        /// 终结执行前的窗口状态校验（无副作用）：窗口必须伴随排序（无排序时窗口返回不确定行序），Skip 必须配 Take（单独 OFFSET 的合法性因数据库而异）。
        /// <para>返回是否处于窗口态，调用方以返回值决定是否走窗口构建路径；窗口态判断与校验规则的单一来源，实体查询基类与投影执行器共用。</para>
        /// </summary>
        /// <param name="orderings">查询级排序链。</param>
        /// <param name="skip">窗口跳过行数；null 表示未设置。</param>
        /// <param name="take">窗口取行数；null 表示未设置。</param>
        /// <returns>处于窗口态（Skip/Take 任一设置）时返回 true。</returns>
        internal static bool ValidateWindowState(List<(ColumnMetadata Column, bool Descending)> orderings, int? skip, int? take)
        {
            var hasWindowState = skip.HasValue || take.HasValue;
            if (hasWindowState && orderings.Count == 0)
                throw new InvalidOperationException("窗口（Skip/Take）要求稳定行序，但当前查询未设置排序（OrderBy/OrderByDescending）；正常链式调用不可达此状态，终结端防御校验。");

            if (skip.HasValue && !take.HasValue)
                throw new InvalidOperationException("Skip 之后必须调用 Take 设置取行数，单独的 OFFSET 在不同数据库间合法性不一，且无界窗口的语义不完整。");

            return hasWindowState;
        }

        /// <summary>
        /// 构建方言窗口 SQL：获取服务器版本信息后委托方言构建器包裹源查询（OFFSET/FETCH 与排序子句构成窗口，行序追加与否由调用方决定）。
        /// </summary>
        /// <param name="dbAccess">数据库访问对象（提供服务器信息与方言构建器）。</param>
        /// <param name="querySql">被包裹的源查询 SQL。</param>
        /// <param name="skip">跳过的行数（OFFSET），非负；0 表示从第一行开始。</param>
        /// <param name="take">取回的行数（FETCH），正数。</param>
        /// <param name="orderBy">ORDER BY 子句（由调用方经 <see cref="BuildOrderClause"/> 构建）。</param>
        /// <param name="appendRowOrder">是否保证输出行序。</param>
        internal static async Task<string> BuildWindowSqlAsync(
            IDbAccess dbAccess,
            string querySql,
            int skip,
            int take,
            string orderBy,
            bool appendRowOrder)
        {
            var serverInfo = await dbAccess.Factory.GetServerInfoAsync().ConfigureAwait(false);
            return dbAccess.ProviderFactory.SqlBuilder.Window.BuildWindowSql(querySql, skip, take, orderBy, appendRowOrder, serverInfo);
        }

        /// <summary>
        /// 构建排序子句：列名经方言引用，ASC/DESC 为固定方向词，逗号连接多键，不接受字符串拼接。
        /// </summary>
        /// <param name="orderings">查询级排序链，不得为空。</param>
        /// <param name="sqlDialect">SQL 方言（标识符引用）。</param>
        /// <param name="flipDescending">是否翻转全部键方向（keyset Before 方向按翻转序取页，取回后内存反转为正向）。</param>
        internal static string BuildOrderClause(List<(ColumnMetadata Column, bool Descending)> orderings, ISqlDialect sqlDialect, bool flipDescending = false)
        {
            // 空链静默返回空串会下游漂移（窗口入口的 orderBy 守卫以费解的消息拦截、纯排序路径拼出悬空的 "ORDER BY"）；
            // 当前调用点均有前置保证（窗口态经 ValidateWindowState 强制排序、纯排序分支以 Count > 0 进入），此为共享构建器的自防御
            if (orderings == null || orderings.Count == 0)
                throw new ArgumentException("排序链为空，无法构建 ORDER BY 子句。", nameof(orderings));

            var parts = new string[orderings.Count];
            for (int i = 0; i < orderings.Count; i++)
            {
                var descending = orderings[i].Descending != flipDescending;
                parts[i] = sqlDialect.QuoteIdentifier(orderings[i].Column.ColumnName) + (descending ? " DESC" : " ASC");
            }

            return string.Join(", ", parts);
        }

        /// <summary>
        /// 以全列 DISTINCT 派生表包裹内层查询（SELECT DISTINCT * FROM (内层) 别名）：DISTINCT 是内层 SELECT 的正常形态，
        /// 五方言均无限制；包裹统一加随机段别名防重名（Oracle 派生表强制别名的要求同时满足）。
        /// <para>调用前提：内层 SQL 已去尾分号且不含顶层 ORDER BY（DISTINCT 下排序列必须在 select 列表内，由 EnsureBaseSqlNoOrderBy 保证）。</para>
        /// <para>DISTINCT 内层以 * 暴露全列，外层排序引用任意列均合法。</para>
        /// </summary>
        /// <param name="innerSql">被包裹的内层查询 SQL（已去尾分号与空白，无顶层 ORDER BY）。</param>
        internal static string WrapDistinctAllColumns(string innerSql)
        {
            var builder = new StringBuilder();
            builder.AppendLine("SELECT DISTINCT * FROM (");
            builder.AppendLine(SqlFormatter.IndentLines(innerSql));
            builder.AppendLine($") {SqlIdentifierHelper.Generate("d")}");
            return builder.ToString();
        }
    }
}
