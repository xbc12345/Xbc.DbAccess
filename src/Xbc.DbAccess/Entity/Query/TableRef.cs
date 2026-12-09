using System.Data.Common;
using System.Text;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 结构化单表查询起源：方言引用表名、映射列清单与 WHERE 片段列表，由 Set 的三个查询入口
    /// （AsQuery / Where / FindAsync）在构建点产出。
    /// <para>与文本起源（FromSql 的 SQL 文本）相对：TableRef 不携带 SQL 文本，查询链终结执行按终结形态
    /// 以所需列集直连组装 SELECT，消除框架自产查询被冗余派生表包裹的形态；WHERE 片段不在构建点
    /// 物化，终结组装时 AND 合并（各自括号包裹），参数按片段顺序串联。</para>
    /// <para>不可变：片段列表在构造时复制定形（无链级追加点），链式派生的查询实例共享同一起源。</para>
    /// </summary>
    internal sealed class TableRef
    {
        private readonly List<string> quotedColumns;

        /// <summary>
        /// 方言引用表名（含 schema 时一并引用）。
        /// </summary>
        public string QuotedTableName { get; }

        /// <summary>
        /// 全部映射列的方言引用列名清单（列序与实体元数据一致，替代 SELECT * 的显式列集）。
        /// </summary>
        public IReadOnlyList<string> QuotedColumns => quotedColumns;

        /// <summary>
        /// WHERE 片段与各自参数（片段不含 WHERE 关键字、不自带顶层括号；多片段合并时各自括号包裹）。
        /// </summary>
        public IReadOnlyList<(string Fragment, DbParameter[] Parameters)> WhereFragments { get; }

        /// <summary>
        /// 以方言引用表名、映射列清单与 WHERE 片段列表初始化结构化单表起源。
        /// </summary>
        /// <param name="quotedTableName">方言引用表名。</param>
        /// <param name="quotedColumns">全部映射列的方言引用列名清单。</param>
        /// <param name="whereFragments">WHERE 片段与参数；null 按空列表处理（无过滤）。</param>
        public TableRef(string quotedTableName,
            List<string> quotedColumns,
            List<(string Fragment, DbParameter[] Parameters)> whereFragments = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(quotedTableName, nameof(quotedTableName));
            Guard.ThrowIfNullOrEmpty(quotedColumns, nameof(quotedColumns));

            QuotedTableName = quotedTableName;
            this.quotedColumns = new List<string>(quotedColumns);

            // 构造时复制定形：片段列表与构造调用方解除引用共享，起源构造后只读
            WhereFragments = whereFragments != null
                ? new List<(string, DbParameter[])>(whereFragments)
                : new List<(string, DbParameter[])>();
        }

        /// <summary>
        /// 合并 WHERE 片段为子句文本（不含 WHERE 关键字）：无片段返回 null（无 WHERE 子句）；
        /// 单片段原样（常态形态不变）；多片段各自括号包裹后 AND 连接（翻译器产物与追加片段均不自带
        /// 顶层括号，直接拼接会在多片段下破坏 AND/OR 优先级）。
        /// </summary>
        /// <param name="additionalFragment">追加片段（如 keyset 游标条件），参与同一括号规则并排在既有片段之后。</param>
        /// <returns>合并后的 WHERE 子句文本；无任何片段时为 null。</returns>
        public string MergeWhereClause(string additionalFragment = null)
        {
            var hasAdditional = !string.IsNullOrEmpty(additionalFragment);
            var count = WhereFragments.Count + (hasAdditional ? 1 : 0);
            if (count == 0)
                return null;

            if (count == 1)
                return hasAdditional ? additionalFragment : WhereFragments[0].Fragment;

            var builder = new StringBuilder();
            for (var i = 0; i < WhereFragments.Count; i++)
            {
                if (i > 0)
                    builder.Append(" AND ");

                builder.Append('(').Append(WhereFragments[i].Fragment).Append(')');
            }

            if (hasAdditional)
                builder.Append(" AND (").Append(additionalFragment).Append(')');

            return builder.ToString();
        }

        /// <summary>
        /// 按片段顺序串联全部片段参数（与合并后 WHERE 子句中的占位顺序一致；追加片段的参数由调用方
        /// 排在其后，与占位顺序一致）。
        /// </summary>
        /// <returns>片段参数数组；无片段时为空数组。</returns>
        public DbParameter[] FlattenParameters()
        {
            if (WhereFragments.Count == 0)
                return Array.Empty<DbParameter>();

            var parameters = new List<DbParameter>();
            foreach (var fragment in WhereFragments)
                parameters.AddRange(fragment.Parameters);

            return parameters.ToArray();
        }

        /// <summary>
        /// 直连组装基础 SELECT：SELECT [DISTINCT] [选择表达式|映射列清单] FROM 表 [WHERE 合并片段] [ORDER BY]，
        /// 经 SqlBuilder 协议产出（门面无方言分支）。实体原样组装形态与构建点 BuildSelectSql 产物完全一致，
        /// 仅组合时机从构建点移到终结点；DISTINCT 为直连前缀（无派生表包裹）。
        /// </summary>
        /// <param name="sqlBuilder">SQL 构建器（SELECT 组装协议）。</param>
        /// <param name="distinct">是否加 DISTINCT 前缀（实体 DISTINCT 直连升级的传递形态）。</param>
        /// <param name="selectExpression">替代映射列清单的单一选择表达式（如 COUNT(*)、聚合表达式、EXISTS 的 SELECT 1）；null 按映射列清单组装。</param>
        /// <param name="orderBy">ORDER BY 子句（经排序子句构建产出，列名经方言引用）；null 不追加。</param>
        /// <param name="additionalWhereFragment">追加 WHERE 片段（如 keyset 游标条件），参与 <see cref="MergeWhereClause"/> 的括号规则。</param>
        public string BuildBaseSelectSql(ISqlBuilder sqlBuilder,
            bool distinct = false,
            string selectExpression = null,
            string orderBy = null,
            string additionalWhereFragment = null)
        {
            Guard.ThrowIfNull(sqlBuilder, nameof(sqlBuilder));

            var columns = selectExpression != null ? new List<string> { selectExpression } : quotedColumns;
            return sqlBuilder.BuildSelectSql(QuotedTableName, columns, MergeWhereClause(additionalWhereFragment), orderBy, distinct);
        }
    }
}
