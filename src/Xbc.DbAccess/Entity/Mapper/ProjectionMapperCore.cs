using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 投影映射委托构建层：按投影计划（<see cref="ProjectionPlan"/>）编译 DbDataReader 到投影结果的映射委托（单列标量/位置构造/对象初始化器）。
    /// <para>仅 <see cref="ProjectionMapper"/> 门面可调用，框架其余层经门面进入。</para>
    /// </summary>
    internal static class ProjectionMapperCore
    {
        /// <summary>
        /// 获取或添加投影映射委托（<see cref="Func{DbDataReader, TResult}"/>），按位置逐列装配；
        /// 单列投影读位置 0，多列投影以构造函数或成员绑定装配，第 i 列用第 i 个列元数据。
        /// </summary>
        /// <typeparam name="T">投影源实体类型（缓存键区分用）。</typeparam>
        /// <typeparam name="TResult">投影结果类型。</typeparam>
        /// <param name="reader">数据读取器（列序同投影列）。</param>
        /// <param name="plan">投影映射计划。</param>
        internal static Func<DbDataReader, TResult> GetOrAddProjectionMapper<T, TResult>(DbDataReader reader, ProjectionPlan plan)
        {
            Guard.ThrowIfNull(reader, nameof(reader));
            Guard.ThrowIfNull(plan, nameof(plan));

            var resultType = typeof(TResult);

            // 形态与结果类型一致性守卫，Positional ⇔ 匿名类型、元组或无成员绑定且携带构造
            var isPositionalShape = plan.ResultShape == ProjectionPlan.Shape.Positional;
            var isPositionalResult = TypeHelper.IsAnonymousType(resultType)
                || TypeHelper.IsValueTuple(resultType)
                || (plan.Members == null && plan.Constructor != null);
            if (isPositionalShape != isPositionalResult)
                throw new InvalidOperationException($"投影形态（{plan.ResultShape}）与结果类型 '{resultType}' 不一致，Positional 形态要求匿名类型、命名类型或元组。");

            var columns = plan.Columns;
            if (reader.FieldCount != columns.Length)
                throw new InvalidOperationException($"投影结果集的列数（{reader.FieldCount}）与投影列数（{columns.Length}）不一致，请核对查询与投影列。");

            // 逐列采集读取器字段类型（缓存键与 getter 选择用）
            var fieldTypes = new Type[columns.Length];
            for (int i = 0; i < columns.Length; i++)
            {
                fieldTypes[i] = reader.GetFieldType(i);
            }

            var key = new ProjectionMapperKey(
                typeof(T),
                resultType,
                columns,
                fieldTypes,
                plan.Members,
                plan.Constructor);

            return (Func<DbDataReader, TResult>)EntityMapperCache.GetOrAddProjectionMapper(
                key, () => CreateProjectionMapper<TResult>(plan, fieldTypes));
        }

        /// <summary>
        /// 创建投影映射委托，按计划结果形态分派，对象初始化器（无参构造函数 + 成员赋值）、位置构造（匿名类型/命名类型/元组按位置映射）、单列标量（直读）。
        /// </summary>
        /// <typeparam name="TResult">投影结果类型。</typeparam>
        /// <param name="plan">投影映射计划。</param>
        /// <param name="fieldTypes">读取器各列的字段类型。</param>
        private static Func<DbDataReader, TResult> CreateProjectionMapper<TResult>(ProjectionPlan plan, Type[] fieldTypes)
        {
            var readerParam = Expression.Parameter(typeof(DbDataReader), "reader");
            var columns = plan.Columns;

            switch (plan.ResultShape)
            {
                case ProjectionPlan.Shape.Scalar:
                    {
                        // 标量分支：单列投影直接返回第 0 列读取表达式，列元数据为 null 时（分组聚合的 COUNT(*) 列）走无元数据读取子分支。
                        // 最终生成表达式树（C# 伪代码）：reader => (string)reader.GetString(0)
                        // 分组聚合的 COUNT(*) 无元数据读取为：reader => reader.GetValue(0)
                        var body = CreateScalarReadExpression(readerParam, 0, columns[0], fieldTypes[0], typeof(TResult));
                        return Expression.Lambda<Func<DbDataReader, TResult>>(body, readerParam).Compile();
                    }
                case ProjectionPlan.Shape.Positional:
                    {
                        // 位置构造分支：按构造函数形参位置映射列，位置即映射，无需成员名；构造函数来自投影计划（参数数与列数一致）。
                        // 最终生成表达式树（C# 伪代码）：reader => new TResult(reader.GetInt32(0), reader.GetString(1))
                        var constructor = plan.Constructor;
                        var constructorParameters = constructor.GetParameters();
                        var arguments = new Expression[columns.Length];

                        for (int i = 0; i < columns.Length; i++)
                        {
                            arguments[i] = CreateScalarReadExpression(readerParam, i, columns[i], fieldTypes[i], constructorParameters[i].ParameterType);
                        }

                        var newBody = Expression.New(constructor, arguments);
                        return Expression.Lambda<Func<DbDataReader, TResult>>(newBody, readerParam).Compile();
                    }
                case ProjectionPlan.Shape.MemberBinding:
                    {
                        // 对象初始化器分支：以计划携带的无参构造函数实例化，按 Members 绑定赋值，绑定序与列序一致。
                        // 最终生成表达式树（C# 伪代码）：reader => {
                        //                                  var dto = new Dto();
                        //                                  dto.Id   = reader.GetInt32(0);   // Members[0] = Id 属性
                        //                                  dto.Name = reader.GetString(1);  // Members[1] = Name 属性
                        //                                  return dto; }
                        var bindings = new MemberBinding[columns.Length];
                        for (int i = 0; i < columns.Length; i++)
                        {
                            // 解析层只产出带公共 setter 的属性或非 initonly 字段两种成员，按形态取成员类型
                            var member = plan.Members[i];
                            var memberType = member is PropertyInfo property
                                ? property.PropertyType
                                : ((FieldInfo)member).FieldType;

                            bindings[i] = Expression.Bind(member, CreateScalarReadExpression(readerParam, i, columns[i], fieldTypes[i], memberType));
                        }

                        var memberInitBody = Expression.MemberInit(Expression.New(plan.Constructor), bindings);
                        return Expression.Lambda<Func<DbDataReader, TResult>>(memberInitBody, readerParam).Compile();
                    }
                default:
                    throw new InvalidOperationException($"不支持的投影结果形态 {plan.ResultShape}。");
            }
        }

        /// <summary>
        /// 构建单列读取表达式（标量投影与多列投影共用）：按列索引读取值并转换到目标类型，含 DBNull 处理分支。
        /// </summary>
        /// <param name="readerParam">读取器参数表达式。</param>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="columnMetadata">列元数据，null 表示无源列。</param>
        /// <param name="fieldType">读取器该列的字段类型。</param>
        /// <param name="targetType">转换目标类型。</param>
        private static Expression CreateScalarReadExpression(ParameterExpression readerParam, int columnIndex, ColumnMetadata columnMetadata, Type fieldType, Type targetType)
        {
            // 无源列元数据的读取分支（分组聚合的 COUNT(*) 列），经实体值转换链转换到目标类型
            if (columnMetadata == null)
                return CreateRawScalarReadExpression(readerParam, columnIndex, targetType);

            // 创建列值读取表达式（策略分派入口：列转换器/JSON/全局转换器/强类型直读/通用兜底）
            var columnReadExpr = ColumnReadExpressionBuilder.CreateColumnReadExpression(
                readerParam, columnIndex, columnMetadata, fieldType);

            // 值表达式（属性类型）→ 目标类型：同型跳过，无转换路径的组合（如 string→Guid）包装为带列名与双类型上下文的异常
            Expression readExpr;
            try
            {
                readExpr = columnReadExpr.Type == targetType
                    ? columnReadExpr
                    : Expression.Convert(columnReadExpr, targetType);
            }
            catch (InvalidOperationException ex)
            {
                throw new NotSupportedException(
                    $"列 '{columnMetadata.PropertyName}'（属性类型 '{columnMetadata.PropertyType}'）" +
                    "与投影目标类型 '{targetType}' 之间无可用的值转换，请使用与列类型匹配的投影结果类型。", ex);
            }

            // 根据 DBNull 处理策略（元数据构建期已解析）生成 NULL 分支
            var dbNullHandling = columnMetadata.DbNullHandling;

            // ProviderException 的前提是目标装不下 null，投影目标可能可空（null 合法），
            // 此时降级为 SkipAssignment 让 NULL 返回默认值
            if (dbNullHandling == DbNullHandling.ProviderException
                && (Nullable.GetUnderlyingType(targetType) != null || !targetType.IsValueType))
                dbNullHandling = DbNullHandling.SkipAssignment;

            switch (dbNullHandling)
            {
                case DbNullHandling.ThrowException:
                    {
                        // 遇 NULL 抛 InvalidCastException，生成：if (reader.IsDBNull(i)) throw new InvalidCastException(...); else return readExpr;
                        var isDbNullCall = ColumnReadExpressionBuilder.CreateIsDbNullCheck(readerParam, columnIndex);
                        var throwExpr = ColumnReadExpressionBuilder.CreateThrowInvalidCastExceptionExpression(columnMetadata.PropertyName, targetType);
                        return Expression.IfThenElse(isDbNullCall, throwExpr, readExpr);
                    }
                case DbNullHandling.SkipAssignment:
                    {
                        // 遇 NULL 跳过赋值，生成：reader.IsDBNull(columnIndex) ? default(TTarget) : readExpr
                        var isDbNullCall = ColumnReadExpressionBuilder.CreateIsDbNullCheck(readerParam, columnIndex);
                        return Expression.Condition(isDbNullCall, Expression.Default(targetType), readExpr);
                    }
                case DbNullHandling.ProviderException:
                    {
                        // 不查 NULL 直接赋值，NULL 由读取通道决定失败形态
                        return readExpr;
                    }
                default:
                    throw new NotSupportedException($"不支持的 DbNullHandling 值 {dbNullHandling}。");
            }
        }

        /// <summary>
        /// 创建无源列元数据的读取表达式（分组聚合的 COUNT(*) 列）：reader.GetValue(i) 经实体值转换链转换到目标类型。
        /// <para>COUNT 结果恒非 NULL 的整数族（不同引擎返回 int/long/decimal 不一），转换链按实报类型对齐；DBNull → default 仅为手工构建的形态兜底。</para>
        /// </summary>
        /// <param name="readerParam">读取器参数表达式。</param>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="targetType">读取值的转换目标类型。</param>
        private static ConditionalExpression CreateRawScalarReadExpression(ParameterExpression readerParam, int columnIndex, Type targetType)
        {
            // 读取值，生成：reader.GetValue(0)
            var getValueCall = ColumnReadExpressionBuilder.CreateGetValueCall(readerParam, columnIndex);

            // 调用 EntityValueConverter.FromDbValue(reader.GetValue(i), typeof(TTarget)) 并转换到目标类型
            var convertCall = ColumnReadExpressionBuilder.CreateFromDbValueCall(getValueCall, targetType);
            var readExpr = Expression.Convert(convertCall, targetType);

            // NULL 检查，生成：reader.IsDBNull(i)
            var isDbNullCall = ColumnReadExpressionBuilder.CreateIsDbNullCheck(readerParam, columnIndex);

            // NULL 时返回目标类型默认值（COUNT 无 NULL，兜底形态保持与其他分支一致的 DBNull 结构）
            // 最终生成表达式树（C# 伪代码）：reader => reader.IsDBNull(i)
            //                              ? default(TTarget)
            //                              : (TTarget)EntityValueConverter.FromDbValue(reader.GetValue(i), typeof(TTarget))
            return Expression.Condition(isDbNullCall, Expression.Default(targetType), readExpr);
        }
    }
}
