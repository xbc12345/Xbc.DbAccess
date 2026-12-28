using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 投影映射计划，解析层产出的构建期契约（结果形态、投影列、成员绑定与绑定构造函数），投影查询链到 <see cref="ProjectionMapper"/> 的统一传递载体。
    /// <para>结果形态由解析层解析选择器时确定并以枚举显式声明（标量/位置构造/成员绑定），非法组合在构建期即拒绝。</para>
    /// </summary>
    internal sealed class ProjectionPlan
    {
        /// <summary>
        /// 投影结果形态。
        /// </summary>
        internal enum Shape
        {
            /// <summary>
            /// 单列标量，返回第 0 列的读取表达式（结果类型即列值类型）。
            /// </summary>
            Scalar,

            /// <summary>
            /// 位置构造类型，按构造函数形参位置映射（匿名类型/元组的唯一公共构造函数或命名类型的编译器绑定的构造函数，构造函数形参序 = 列序）。
            /// </summary>
            Positional,

            /// <summary>
            /// 对象初始化器，无参构造函数按成员绑定赋值（绑定序 = 列序）。
            /// </summary>
            MemberBinding
        }

        /// <summary>
        /// 投影结果形态。
        /// </summary>
        internal Shape ResultShape { get; }

        /// <summary>
        /// 投影列元数据组（列序 = 结果集列序），分组聚合的 COUNT(*) 列为 null。
        /// </summary>
        internal ColumnMetadata[] Columns { get; }

        /// <summary>
        /// 对象初始化器各列绑定的目标成员（绑定序 = 列序），仅 <see cref="Shape.MemberBinding"/> 形态非空。
        /// </summary>
        internal MemberInfo[] Members { get; }

        /// <summary>
        /// 装配构造函数，位置形态为匿名类型/元组的唯一公共构造函数，或命名类型的编译器绑定的构造函数（构造函数形参序 = 列序）；
        /// 对象初始化器形态为无参构造函数；仅 Scalar 形态为 null。
        /// </summary>
        public ConstructorInfo Constructor { get; }

        private ProjectionPlan(Shape shape, ColumnMetadata[] columns, MemberInfo[] members, ConstructorInfo constructor)
        {
            // null 或空列元数据组在构建期即拒绝（null 元素是 COUNT 列的合法形态，不拦）
            if (columns == null || columns.Length == 0)
                throw new ArgumentException("投影列元数据组不能为空。", nameof(columns));

            switch (shape)
            {
                case Shape.Scalar:
                    if (members != null)
                        throw new InvalidOperationException("标量投影计划不应携带成员绑定。");

                    if (constructor != null)
                        throw new InvalidOperationException("标量投影计划不应携带构造函数。");

                    break;

                case Shape.Positional:
                    if (members != null)
                        throw new InvalidOperationException("位置构造投影计划按构造函数形参位置映射，不应携带成员绑定。");

                    if (constructor == null)
                        throw new ArgumentNullException(nameof(constructor), "位置构造投影计划必须携带构造函数。");

                    // 一致性守卫：构造函数形参序 = 列序是位置装配的前提，构建期即拒绝（错位若穿透到首次执行才暴露，难排查）
                    if (constructor.GetParameters().Length != columns.Length)
                        throw new ArgumentException($"投影构造函数的参数数（{constructor.GetParameters().Length} 个）与投影列数（{columns.Length} 个）不一致。", nameof(constructor));

                    break;

                case Shape.MemberBinding:
                    if (members == null || members.Length != columns.Length)
                        throw new InvalidOperationException($"对象初始化器投影计划的成员数（{members?.Length ?? 0}）与投影列数（{columns.Length}）不一致。");

                    if (constructor == null)
                        throw new InvalidOperationException("对象初始化器投影计划须携带无参构造函数。");

                    break;

                default:
                    throw new InvalidOperationException($"未知的投影结果形态 {shape}。");
            }

            ResultShape = shape;
            Columns = columns;
            Members = members;
            Constructor = constructor;
        }

        /// <summary>
        /// 创建单列标量投影计划（单列成员访问等非映射形态）。
        /// </summary>
        /// <param name="column">投影列元数据。</param>
        internal static ProjectionPlan Scalar(ColumnMetadata column)
        {
            return new ProjectionPlan(Shape.Scalar, new[] { column }, null, null);
        }

        /// <summary>
        /// 创建位置构造投影计划（匿名类型/命名类型/元组，构造函数形参序 = 列序）。
        /// </summary>
        /// <param name="columns">投影列元数据组。</param>
        /// <param name="constructor">构造函数，命名类型构造函数为编译器绑定结果，匿名类型/元组为类型唯一公共构造函数。</param>
        internal static ProjectionPlan Positional(ColumnMetadata[] columns, ConstructorInfo constructor)
        {
            return new ProjectionPlan(Shape.Positional, columns, null, constructor);
        }

        /// <summary>
        /// 创建对象初始化器投影计划（成员绑定，绑定序 = 列序），无参构造函数在此解析并固化进计划。
        /// </summary>
        /// <param name="columns">投影列元数据组。</param>
        /// <param name="members">各列绑定的目标成员（与列序一一对应）。</param>
        /// <param name="resultType">投影结果类型，须提供公共无参构造函数。</param>
        internal static ProjectionPlan MemberBinding(ColumnMetadata[] columns, MemberInfo[] members, Type resultType)
        {
            // 一致性守卫：成员绑定以无参构造函数实例化后按成员赋值填充，无公共无参构造函数的结果类型在构建计划时即显式失败（早于首次执行）
            var constructor = resultType.GetConstructor(Type.EmptyTypes);
            if (constructor == null)
                throw new InvalidOperationException($"对象初始化器投影的结果类型 '{resultType}' 必须提供公共无参构造函数。");

            return new ProjectionPlan(Shape.MemberBinding, columns, members, constructor);
        }
    }
}
