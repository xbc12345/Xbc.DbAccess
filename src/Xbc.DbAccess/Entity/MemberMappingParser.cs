using System.Linq.Expressions;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 成员映射形态的统一解析器，供投影列解析、条件更新的 SET 赋值翻译与聚合键选择器共用。
    /// <para>识别对象初始化器、匿名类型、元组与命名类型的对象创建表达式四种形态，产出 (成员名, 右侧表达式) 配对序列；
    /// 混合形态与非简单赋值绑定的守卫在此统一执行，配对解释与空形态消息归调用方。</para>
    /// </summary>
    internal static class MemberMappingParser
    {
        /// <summary>
        /// 尝试将表达式体解析为成员映射形态并枚举配对，返回形态识别结果（<see cref="MemberMappingKind.None"/> 时 <paramref name="mappings"/> 为 null）。
        /// </summary>
        /// <param name="expression">表达式体（调用方已剥离外层转换节点）。</param>
        /// <param name="mappings">配对序列（各形态的排序与成员名规则见 <see cref="MemberMappingKind"/>）；空形态为空列表。</param>
        public static MemberMappingKind TryParse(Expression expression, out List<(string MemberName, Expression ValueExpression)> mappings)
        {
            mappings = null;
            switch (expression)
            {
                case MemberInitExpression memberInit:
                    // 带参构造函数的实参无法映射到成员名配对，静默忽略会让调用方误以为实参已生效，显式失败
                    if (memberInit.NewExpression.Arguments.Count > 0)
                        throw new NotSupportedException("不支持带参数的构造函数（x => new T(...) { ... }），请使用无参构造函数初始化器或匿名类型。");

                    // 例如：x => new T { Id = x.Id, Name = x.Name } ⇒ (Id, x.Id) (Name, x.Name)
                    mappings = new List<(string MemberName, Expression ValueExpression)>(memberInit.Bindings.Count);
                    foreach (var binding in memberInit.Bindings)
                    {
                        if (binding.BindingType != MemberBindingType.Assignment)
                            throw new NotSupportedException($"不支持成员绑定类型 '{binding.BindingType}'，仅支持简单赋值绑定。");

                        var memberAssignment = (MemberAssignment)binding;
                        mappings.Add((memberAssignment.Member.Name, memberAssignment.Expression));
                    }

                    return MemberMappingKind.Initializer;

                case NewExpression newExpression:
                    mappings = new List<(string MemberName, Expression ValueExpression)>(newExpression.Arguments.Count);

                    // 匿名类型：编译器保证 Members 与 Arguments 一一对应且构造体纯赋值，位置配对安全
                    // 例如：x => new { x.Id, x.Name } ⇒ (Id, x.Id) (Name, x.Name)
                    if (TypeHelper.IsAnonymousType(newExpression.Type))
                    {
                        for (int i = 0; i < newExpression.Arguments.Count; i++)
                        {
                            mappings.Add((newExpression.Members[i].Name, newExpression.Arguments[i]));
                        }

                        return MemberMappingKind.AnonymousType;
                    }

                    // 元组创建（显式 ValueTuple 构造函数调用或手工构建表达式树可达）：按元素序配对，成员名恒为 null（无元素名可提取）
                    // 例如：x => new ValueTuple<int, string>(x.Id, x.Name) ⇒ (null, x.Id) (null, x.Name)
                    if (TypeHelper.IsValueTuple(newExpression.Type))
                    {
                        foreach (var argument in newExpression.Arguments)
                        {
                            mappings.Add((null, argument));
                        }

                        return MemberMappingKind.Tuple;
                    }

                    // 命名类型的对象创建表达式：按实参序配对，成员名恒为 null（构造函数实参不携带成员名，位置即映射）；
                    // 零实参的 new T() 也归这里，产出空配对，空形态消息由调用方统一报出
                    // 例如：x => new T(x.Id, x.Name) ⇒ (null, x.Id) (null, x.Name)
                    foreach (var argument in newExpression.Arguments)
                    {
                        mappings.Add((null, argument));
                    }

                    return MemberMappingKind.NamedTypeConstructor;

                case MethodCallExpression methodCall:
                    // 元组创建（Create 调用形态，元组字面量在表达式树中不可编译）：按元素序配对，成员名恒为 null（不携带元素名）
                    // 例如：x => ValueTuple.Create(x.Id, x.Name) ⇒ (null, x.Id) (null, x.Name)
                    if (methodCall.Method.DeclaringType == typeof(ValueTuple) && methodCall.Method.Name == "Create")
                    {
                        mappings = new List<(string MemberName, Expression ValueExpression)>(methodCall.Arguments.Count);
                        foreach (var argument in methodCall.Arguments)
                        {
                            mappings.Add((null, argument));
                        }

                        return MemberMappingKind.Tuple;
                    }

                    return MemberMappingKind.None;

                default:
                    return MemberMappingKind.None;
            }
        }
    }
}
