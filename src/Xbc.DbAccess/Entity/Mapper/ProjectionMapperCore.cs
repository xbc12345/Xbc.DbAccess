using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 投影映射委托构建层，按投影计划（<see cref="ProjectionPlan"/>）编译 DbDataReader 到投影结果的映射委托。
    /// </summary>
    internal static class ProjectionMapperCore
    {
        /// <summary>
        /// 获取或添加投影映射委托（<see cref="Func{DbDataReader, TResult}"/>），按位置逐列装配；
        /// 单列投影读位置 0，多列投影以构造函数或成员绑定装配，列与列元数据按位置一一对应。
        /// </summary>
        /// <typeparam name="T">投影源实体类型（缓存键区分用）。</typeparam>
        /// <typeparam name="TResult">投影结果类型。</typeparam>
        /// <param name="reader">数据读取器（列序同投影列）。</param>
        /// <param name="plan">投影映射计划。</param>
        internal static Func<DbDataReader, TResult> GetOrAddProjectionMapper<T, TResult>(DbDataReader reader, ProjectionPlan plan)
        {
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
                typeof(TResult),
                columns,
                fieldTypes,
                plan.Members,
                plan.Constructor);

            return (Func<DbDataReader, TResult>)EntityMapperCache.GetOrAddProjectionMapper(
                key, () => CreateProjectionMapper<TResult>(plan, fieldTypes));
        }

        /// <summary>
        /// 创建投影映射委托，按计划结果形态分派：单列标量（直读）、位置构造（匿名类型/命名类型/元组按位置映射）、对象初始化器（无参构造函数 + 成员赋值）。
        /// </summary>
        private static Func<DbDataReader, TResult> CreateProjectionMapper<TResult>(ProjectionPlan plan, Type[] fieldTypes)
        {
            var readerParam = Expression.Parameter(typeof(DbDataReader), "reader");
            var columns = plan.Columns;

            switch (plan.ResultShape)
            {
                case ProjectionPlan.Shape.Scalar:
                    {
                        // 标量分支：单列投影直接返回第 0 列读取表达式，列元数据为 null 时（分组聚合的 COUNT(*) 列）走无元数据读取子分支。
                        // 最终生成（C# 伪代码，string 列）：reader => (string)reader.GetString(0)
                        // 无元数据列（COUNT(*)）可直读时：reader => reader.GetInt32(0)，否则：reader => (TResult)DbValueConvert.ChangeType(reader.GetValue(0), typeof(TResult))
                        var body = CreateScalarReadExpression(readerParam, 0, columns[0], fieldTypes[0], typeof(TResult));
                        return Expression.Lambda<Func<DbDataReader, TResult>>(body, readerParam).Compile();
                    }
                case ProjectionPlan.Shape.Positional:
                    {
                        // 位置构造分支：按构造函数形参位置映射列，位置即映射，无需成员名；构造函数来自投影计划（参数数与列数一致）。
                        // 最终生成（C# 伪代码）：reader => new TResult(reader.GetInt32(0), reader.GetString(1))
                        var constructorParameters = plan.Constructor.GetParameters();
                        var arguments = new Expression[columns.Length];

                        for (int i = 0; i < columns.Length; i++)
                        {
                            arguments[i] = CreateScalarReadExpression(readerParam, i, columns[i], fieldTypes[i], constructorParameters[i].ParameterType);
                        }

                        var newBody = Expression.New(plan.Constructor, arguments);
                        return Expression.Lambda<Func<DbDataReader, TResult>>(newBody, readerParam).Compile();
                    }
                case ProjectionPlan.Shape.MemberBinding:
                    {
                        // 对象初始化器分支：以计划携带的无参构造函数实例化，按 Members 绑定赋值，绑定序与列序一致。
                        // 最终生成（C# 伪代码）：reader => {
                        //                                  var dto = new Dto();
                        //                                  dto.Id   = reader.GetInt32(0);
                        //                                  dto.Name = reader.GetString(1);
                        //                                  return dto; }
                        var bindings = new MemberBinding[columns.Length];
                        for (int i = 0; i < columns.Length; i++)
                        {
                            // 解析层只产出带公共 setter 的属性或非 initonly 字段两种成员，按形态取成员类型
                            var member = plan.Members[i];
                            var targetType = member is PropertyInfo property
                                ? property.PropertyType
                                : ((FieldInfo)member).FieldType;

                            bindings[i] = Expression.Bind(member, CreateScalarReadExpression(readerParam, i, columns[i], fieldTypes[i], targetType));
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
            // 无源列元数据的读取分支（分组聚合的 COUNT(*) 列），交由读取构建层按字段类型分派（可直读时免装箱，否则 GetValue 兜底）
            if (columnMetadata == null)
                return ColumnReadExpressionBuilder.CreateValueReadExpression(readerParam, columnIndex, fieldType, targetType);

            // 创建列值读取表达式，策略分派：EnumAsString → JSON → 列级转换器 → 全局转换器 → 取值（强类型直读和通用转换兜底）
            var columnReadExpr = ColumnReadExpressionBuilder.CreateColumnReadExpression(readerParam, columnIndex, columnMetadata, fieldType);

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
                throw new NotSupportedException($"列 '{columnMetadata.PropertyName}' 的属性类型 '{columnMetadata.PropertyType}' 无法转换为投影目标类型 '{targetType}'。", ex);
            }

            // ProviderException 的前提是目标装不下 null，投影目标可能可空（null 合法），
            // 此时降级为 SkipAssignment 让 NULL 返回默认值
            var dbNullHandling = columnMetadata.DbNullHandling;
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
    }
}
