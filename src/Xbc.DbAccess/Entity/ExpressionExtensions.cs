using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 表达式扩展与工具，WHERE/HAVING/SET 翻译的共享基础设施；求值子树由调用方编译求值并参数化，闭包值永不内联进 SQL。
    /// </summary>
    internal static class ExpressionExtensions
    {
        /// <summary>
        /// 剥离表达式外层的类型转换节点（Convert/ConvertChecked/TypeAs），枚举比较、可空值类型装箱等场景会产生包裹。
        /// </summary>
        /// <param name="expression">待剥离表达式。</param>
        public static Expression StripConversions(this Expression expression)
        {
            Guard.ThrowIfNull(expression, nameof(expression));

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
        /// 尝试剥离可空值类型的 .Value 访问（x.Score.Value → x.Score），经 Nullable 声明类型过滤自定义同名成员，非 .Value 形态不解包。
        /// </summary>
        /// <param name="expression">待解包表达式（已剥离转换节点）。</param>
        /// <param name="unwrapped">解包结果，命中时为内层表达式，未命中时为原表达式。</param>
        public static bool TryUnwrapNullableValue(this Expression expression, out Expression unwrapped)
        {
            Guard.ThrowIfNull(expression, nameof(expression));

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
        /// 编译求值表达式（调用方须先行确认子树不引用 lambda 参数，否则 Compile 抛"变量未定义"的模糊异常）。
        /// </summary>
        /// <param name="expression">待求值表达式。</param>
        public static object Evaluate(this Expression expression)
        {
            Guard.ThrowIfNull(expression, nameof(expression));

            // DynamicInvoke 在 .NET Framework 上会把用户代码抛出的异常包装为 TargetInvocationException，解包还原原始异常
            try
            {
                return Expression.Lambda(expression).Compile().DynamicInvoke();
            }
            catch (TargetInvocationException ex)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException ?? ex).Throw();
                throw;// 不可达，保持方法有返回路径
            }
        }

        /// <summary>
        /// 构建逻辑 And 表达式。
        /// </summary>
        /// <param name="left">左表达式。</param>
        /// <param name="right">右表达式。</param>
        public static Expression<Func<T, bool>> AndAlso<T>(this Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
        {
            Guard.ThrowIfNull(left, nameof(left));
            Guard.ThrowIfNull(right, nameof(right));

            return Combine(left, right, Expression.AndAlso);
        }

        /// <summary>
        /// 构建逻辑 Or 表达式。
        /// </summary>
        /// <param name="left">左表达式。</param>
        /// <param name="right">右表达式。</param>
        public static Expression<Func<T, bool>> OrElse<T>(this Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
        {
            Guard.ThrowIfNull(left, nameof(left));
            Guard.ThrowIfNull(right, nameof(right));

            return Combine(left, right, Expression.OrElse);
        }

        /// <summary>
        /// 构建逻辑 Not 表达式。
        /// </summary>
        /// <param name="predicate">原表达式。</param>
        public static Expression<Func<T, bool>> Not<T>(this Expression<Func<T, bool>> predicate)
        {
            Guard.ThrowIfNull(predicate, nameof(predicate));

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
