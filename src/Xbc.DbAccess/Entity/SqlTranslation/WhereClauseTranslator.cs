using System.Linq.Expressions;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 谓词表达式（<c>Expression&lt;Func&lt;T,bool&gt;&gt;</c>）到 SQL WHERE 片段的翻译器，条件 UPDATE/DELETE 与查询、聚合、keyset 分页过滤的共享基础设施。
    /// <para>支持的表达式形态与拒绝立场由基类 <see cref="SqlPredicateTranslatorBase"/> 统一承载；SQL 方言（标识符引用、参数上限）与参数构建器经构造函数注入，本类提供程序无关。</para>
    /// <para>实例仅支持单次 <see cref="Translate"/>（WHERE 文本与参数在实例字段上累积，重复调用抛 <see cref="InvalidOperationException"/>），调用方每次翻译新建实例。</para>
    /// </summary>
    internal sealed class WhereClauseTranslator : SqlPredicateTranslatorBase
    {
        /// <summary>
        /// 初始化 WHERE 条件翻译器。
        /// </summary>
        /// <param name="metadata">实体元数据。</param>
        /// <param name="sqlDialect">SQL 方言（提供标识符引用与单语句参数上限）。</param>
        /// <param name="parameterBuilder">参数构建器（创建带提供程序前缀的 DbParameter，SQL 文本直接引用其 ParameterName）。</param>
        /// <param name="parameterNameAllocator">参数名分配器（与 SET 子句共享时须传入同一实例）。</param>
        public WhereClauseTranslator(
            EntityMetadata metadata,
            ISqlDialect sqlDialect,
            IDbParameterBuilder parameterBuilder,
            ParameterNameAllocator parameterNameAllocator)
            : base(metadata, sqlDialect, parameterBuilder, parameterNameAllocator)
        {
        }

        /// <summary>
        /// 翻译谓词表达式为 WHERE 条件片段与参数清单。
        /// <para>支持形态与拒绝立场由基类 <see cref="SqlPredicateTranslatorBase"/> 统一承载，语境差异（列解析、拒绝消息）在本类注入；
        /// 不支持的形态与列一律抛 <see cref="NotSupportedException"/>。</para>
        /// </summary>
        /// <param name="predicate">谓词表达式，如 <c>x => x.Age &gt; 18</c>。</param>
        /// <returns>翻译结果。</returns>
        public WhereClauseTranslation Translate(LambdaExpression predicate)
        {
            Guard.ThrowIfNull(predicate, nameof(predicate));

            var (fragment, parameters) = TranslateCore(predicate);
            return new WhereClauseTranslation
            {
                WhereClause = fragment,
                Parameters = parameters
            };
        }

        /// <summary>
        /// 解析裸列成员访问为列元数据（内部剥离编译器转换节点）：仅接受 lambda 参数上的单级属性访问。
        /// <para>参数根上的成员但不是映射列时抛出异常（导航属性或未映射成员）；
        /// 参数根上的多级成员路径同样抛出异常（嵌套成员无法直接翻译为列）；
        /// JSON 列与并发令牌列不具备查询条件资格，此处统一拦截。</para>
        /// </summary>
        /// <param name="expression">待解析表达式。</param>
        /// <returns>命中的列元数据；表达式与实体列无关（如闭包变量）时返回 null。</returns>
        protected override ColumnMetadata TryResolveColumn(Expression expression)
        {
            var member = expression.StripConversions() as MemberExpression;
            if (member == null)
                return null;

            // 参数根直连成员（x => x.Col）：必须命中映射列，导航属性/未映射成员显式失败
            if (member.Expression == predicateParameter)
            {
                var column = metadata.GetColumn(member.Member.Name);
                if (column == null)
                    throw new NotSupportedException($"属性 '{member.Member.Name}' 不是实体 '{metadata.EntityType}' 的映射列，WHERE 条件不支持未映射属性。");

                // JSON 存储属性参与条件比较的是序列化文本而非结构化内容，语义不明确
                if (column.IsJson)
                    throw new NotSupportedException($"属性 '{column.PropertyName}' 启用了 JSON 存储（[Column(IsJson = true)]），不支持参与 WHERE 条件比较。");

                // 并发令牌由框架乐观锁专用管理（SET 自动换发、乐观锁条件由框架内部拼接生成），用户查询条件不参与
                if (column.IsConcurrencyToken)
                    throw new NotSupportedException($"属性 '{column.PropertyName}' 标记为并发令牌（[Column(IsConcurrencyToken = true)]），由框架乐观锁专用管理，不支持参与 WHERE 条件比较。");

                return column;
            }

            // 参数根的多级成员路径（x => x.Nav.Prop）：导航属性无法翻译为列
            //（根判定沿链上溯，与闭包根链 _filter.SubName 的区分判据单点在 MemberAccessor.IsParameterRooted）
            if (MemberAccessor.IsParameterRooted(predicateParameter, member))
            {
                // 可空列的 .Value 解包（x.IsApproved.Value）：剥离后按内层列翻译（仅可空列命中）；
                // null 行为已知差异：C# 中 null 列的 .Value 访问抛异常，翻译为 SQL 后 NULL 行静默排除（类 doc 已声明）
                var unwrapped = member.UnwrapNullableValue();
                if (unwrapped != member)
                {
                    var innerColumn = TryResolveColumn(unwrapped);
                    if (innerColumn != null && innerColumn.UnderlyingType != null)
                        return innerColumn;
                }

                // 可空列的 HasValue 出现在非常规位置（方法调用参数等，谓词与比较位置已在前置分支处理）：
                // 给出针对性引导而非泛泛的嵌套成员路径拒绝
                if (member.IsNullableHasValue())
                    throw new NotSupportedException($"不支持 '{member}'：HasValue 请直接作为谓词使用、比较布尔值（== true）或改写为 != null。");

                throw new NotSupportedException($"不支持嵌套成员路径 '{member}'，WHERE 条件仅支持实体列。");
            }

            // 其余为闭包根成员（x => x.Col == localVar.Field）：与实体列无关，返回 null 交由求值路径参数化
            return null;
        }
    }
}
