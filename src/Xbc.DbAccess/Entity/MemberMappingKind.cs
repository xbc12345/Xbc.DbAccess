namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 成员映射形态，表达式体的识别结果。
    /// </summary>
    internal enum MemberMappingKind
    {
        /// <summary>非成员映射的写法（例如：x => x.Name、x => x.Age + 1、x => new List&lt;int&gt; { 1 }），如何处理由调用方决定。</summary>
        None,

        /// <summary>对象初始化器，来源于 MemberInitExpression。
        /// 例如：x => new Dto { Id = x.Id, Name = x.Name }，成员名与右侧表达式按书写顺序配对出 (Id, x.Id) 和 (Name, x.Name)。</summary>
        Initializer,

        /// <summary>匿名类型的对象创建表达式，来源于 NewExpression。
        /// 例如：x => new { x.Id, x.Name }，属性名与实参按位置顺序配对出 (Id, x.Id) 和 (Name, x.Name)。</summary>
        AnonymousType,

        /// <summary>元组创建，来源于 NewExpression 的显式 ValueTuple 构造与 MethodCallExpression 的 ValueTuple.Create。
        /// 例如：x => ValueTuple.Create(x.Id, x.Name)，按元素顺序配对，成员名恒为 null（元组元素没有名字）。</summary>
        Tuple,

        /// <summary>命名类型的对象创建表达式，来源于 NewExpression。
        /// 例如：x => new Dto(x.Id, x.Name)，按实参顺序配对，成员名恒为 null（实参没有名字）；
        /// 零实参的 new T() 也归这里（空配对，空形态消息由调用方统一报出）。</summary>
        NamedTypeConstructor
    }
}
