using System.Linq.Expressions;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 表达式参数替换访问器，将表达式中的源参数替换为目标参数。
    /// </summary>
    internal sealed class ParameterReplaceVisitor : ExpressionVisitor
    {
        private readonly ParameterExpression source;
        private readonly ParameterExpression target;

        public ParameterReplaceVisitor(ParameterExpression source, ParameterExpression target)
        {
            this.source = source;
            this.target = target;
        }

        /// <summary>
        /// 访问参数表达式，若匹配源参数则替换为目标参数。
        /// </summary>
        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == source)
                return target;

            return base.VisitParameter(node);
        }
    }
}
