using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 表达式树处理工具，转换剥离、闭包求值与逻辑合并。
    /// </summary>
    internal static class ExpressionExtensions
    {
        /// <summary>
        /// 剥离表达式外层的类型转换节点（Convert/ConvertChecked/TypeAs），枚举比较、可空值类型装箱等场景会产生包裹。
        /// </summary>
        public static Expression StripConversions(this Expression expression)
        {
            var current = expression;
            while (current.NodeType == ExpressionType.Convert
                || current.NodeType == ExpressionType.ConvertChecked
                || current.NodeType == ExpressionType.TypeAs)
            {
                current = ((UnaryExpression)current).Operand;
            }

            return current;
        }

        /// <summary>
        /// 尝试剥离可空值类型的 .Value 访问（x.Score.Value → x.Score），未命中时返回 false、表达式原样带出。
        /// </summary>
        public static bool TryUnwrapNullableValue(this Expression expression, out Expression unwrapped)
        {
            if (expression is MemberExpression member
                && member.Member.Name == "Value"
                && Nullable.GetUnderlyingType(member.Member.DeclaringType) != null)
            {
                unwrapped = member.Expression;
                return true;
            }

            unwrapped = expression;
            return false;
        }

        /// <summary>
        /// 编译求值表达式，子树须不引用 lambda 参数（否则 Compile 抛变量未定义的模糊异常）。
        /// </summary>
        public static object Evaluate(this Expression expression)
        {
            // DynamicInvoke 在 .NET Framework 上会把用户代码抛出的异常包装为 TargetInvocationException，解包还原原始异常
            try
            {
                return Expression.Lambda(expression).Compile().DynamicInvoke();
            }
            catch (TargetInvocationException ex)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException ?? ex).Throw();
                throw;
            }
        }

        /// <summary>
        /// 构建逻辑 And 表达式。
        /// </summary>
        /// <param name="left">左表达式。</param>
        /// <param name="right">右表达式。</param>
        public static Expression<Func<T, bool>> AndAlso<T>(this Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
        {
            return Combine(left, right, Expression.AndAlso);
        }

        /// <summary>
        /// 构建逻辑 Or 表达式。
        /// </summary>
        /// <param name="left">左表达式。</param>
        /// <param name="right">右表达式。</param>
        public static Expression<Func<T, bool>> OrElse<T>(this Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
        {
            return Combine(left, right, Expression.OrElse);
        }

        /// <summary>
        /// 构建逻辑 Not 表达式。
        /// </summary>
        public static Expression<Func<T, bool>> Not<T>(this Expression<Func<T, bool>> predicate)
        {
            var body = Expression.Not(predicate.Body);
            return Expression.Lambda<Func<T, bool>>(body, predicate.Parameters);
        }

        /// <summary>
        /// 使用指定的二元运算合并两个表达式，统一参数引用。
        /// </summary>
        /// <param name="left">左表达式。</param>
        /// <param name="right">右表达式。</param>
        /// <param name="func">二元运算工厂。</param>
        private static Expression<Func<T, bool>> Combine<T>(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right, Func<Expression, Expression, BinaryExpression> func)
        {
            // 右操作数参数统一为左参数：x=> x.Id == 1 与 y=> y.Name == "张三" 经 AndAlso 合并为 x=> x.Id == 1 && x.Name == "张三"
            var parameter = left.Parameters[0];
            var newLeft = left.Body;
            var newRight = new ParameterReplaceVisitor(right.Parameters[0], parameter).Visit(right.Body);
            var binaryExpr = func(newLeft, newRight);
            return Expression.Lambda<Func<T, bool>>(binaryExpr, parameter);
        }
    }
}
