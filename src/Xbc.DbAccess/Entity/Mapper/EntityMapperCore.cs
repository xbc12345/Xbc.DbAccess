using System.Data.Common;
using System.Linq.Expressions;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体映射委托构建层：构建表达式树（new TEntity → 逐列赋值 → 返回实体）并编译为 DbDataReader 到实体的映射委托。
    /// <para>仅 <see cref="EntityMapper"/> 门面可调用，框架其余层经门面进入。</para>
    /// </summary>
    internal static class EntityMapperCore
    {
        /// <summary>
        /// 获取或添加实体映射委托，构造缓存键（实体类型 + 读取器架构哈希）后经 <see cref="EntityMapperCache"/> 取用，未命中时由 <see cref="CreateMapper"/> 构建。
        /// </summary>
        /// <param name="entityType">实体类型。</param>
        /// <param name="reader">数据读取器。</param>
        internal static Delegate GetOrAddMapper(Type entityType, DbDataReader reader)
        {
            var key =
            (
                EntityType: entityType,
                SchemaHash: GetSchemaHash(reader)
            );
            return EntityMapperCache.GetOrAddEntityMapper(key, () => CreateMapper(entityType, reader));
        }

        /// <summary>
        /// 计算数据读取器架构的哈希值。基于所有列的名称和类型生成 64 位 FNV-1a 哈希，用于区分不同 SQL 查询的结果集架构。
        /// </summary>
        private static long GetSchemaHash(DbDataReader reader)
        {
            unchecked
            {
                // FNV-1a 64 位偏移基数与质数；64 位宽度降低大量列组合下的碰撞概率，避免不同架构共用同一映射委托导致错列赋值
                const ulong offsetBasis = 14695981039346656037;
                const ulong prime = 1099511628211;

                var hash = offsetBasis;
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    hash = (hash ^ (ulong)reader.GetName(i).GetHashCode()) * prime;
                    hash = (hash ^ (ulong)reader.GetFieldType(i).GetHashCode()) * prime;
                }

                return (long)hash;
            }
        }

        /// <summary>
        /// 构建列索引映射与表达式树主体，编译为从数据读取器到实体的映射委托。
        /// </summary>
        private static Delegate CreateMapper(Type entityType, DbDataReader reader)
        {
            var columnMapping = CreateColumnIndexMapping(entityType, reader);

            // 动态创建泛型委托类型 Func<DbDataReader, TEntity>；
            // 实体为引用类型时，该委托可经协变强转为 Func<DbDataReader, object>（非泛型门面调用点内联强转），无需单独编译对象版本。
            // 最终生成表达式树（C# 伪代码）：reader => {
            //                                  var entity = new T();
            //                                  entity.Id = reader.GetInt32(0);
            //                                  entity.Name = reader.GetString(1);
            //                                  return entity; }
            var readerParam = Expression.Parameter(typeof(DbDataReader), "reader");
            var entityVar = Expression.Variable(entityType, "entity");
            var statements = new List<Expression>
            {
                Expression.Assign(entityVar, Expression.New(entityType))
            };

            // 逐列生成赋值语句，getter 按读取器实际字段类型选择，兼容聚合列等字段类型与属性类型不一致的场景
            foreach (var mapping in columnMapping)
            {
                int columnIndex = mapping.Key;
                statements.Add(CreateAssignmentExpression(
                    readerParam,
                    entityVar,
                    columnIndex,
                    mapping.Value,
                    reader.GetFieldType(columnIndex)));
            }

            statements.Add(entityVar);// 返回 entityVar 变量值

            // 组装为表达式块并编译为可执行委托
            var delegateType = typeof(Func<,>).MakeGenericType(typeof(DbDataReader), entityType);
            var body = Expression.Block(new[] { entityVar }, statements);
            return Expression.Lambda(delegateType, body, readerParam).Compile();
        }

        /// <summary>
        /// 按列名匹配实体属性，生成列索引到列元数据的映射。
        /// <para>未匹配列输出警告不抛异常（允许额外列）；同一属性被多列匹配时输出警告，后列赋值覆盖前列。</para>
        /// </summary>
        private static Dictionary<int, ColumnMetadata> CreateColumnIndexMapping(Type entityType, DbDataReader reader)
        {
            // 构建列名到列元数据的映射；列名唯一性由元数据构建时的判重保证（忽略大小写）
            var entityMetadata = EntityMetadataCache.GetMetadata(entityType);
            var propertyMap = new Dictionary<string, ColumnMetadata>(StringComparer.OrdinalIgnoreCase);

            foreach (var column in entityMetadata.Columns)
            {
                propertyMap[column.ColumnName] = column;
            }

            var columnMapping = new Dictionary<int, ColumnMetadata>();
            var firstMappedIndex = new Dictionary<ColumnMetadata, int>();// 各属性首个映射索引（结果集重复列检测，元数据为引用身份）

            for (int i = 0; i < reader.FieldCount; i++)
            {
                var columnName = reader.GetName(i);// 列名
                if (propertyMap.TryGetValue(columnName, out var columnMetadata))
                {
                    if (firstMappedIndex.TryGetValue(columnMetadata, out var firstIndex))
                        DbAccessDiagnosticLog.Warn(nameof(EntityMapperCore),
                            "查询结果中的第 {Index} 列 '{ColumnName}' 与第 {FirstIndex} 列重复映射到实体类型 '{EntityType}' 的属性 '{PropertyName}'，后列赋值将覆盖前列，若非有意重复请核对 SELECT 列。",
                            i, columnName, firstIndex, entityType, columnMetadata.PropertyName);
                    else
                        firstMappedIndex[columnMetadata] = i;

                    columnMapping[i] = columnMetadata;
                }
                else
                {
                    DbAccessDiagnosticLog.Warn(nameof(EntityMapperCore), "查询结果中的列 '{ColumnName}' 在实体类型 '{EntityType}' 中未找到可映射的属性。", columnName, entityType);
                }
            }

            return columnMapping;
        }

        /// <summary>
        /// 创建属性赋值表达式，按 <see cref="DbNullHandling"/> 策略生成 NULL 分支。
        /// </summary>
        private static Expression CreateAssignmentExpression(
            ParameterExpression readerParam,
            ParameterExpression entityVar,
            int columnIndex,
            ColumnMetadata columnMetadata,
            Type fieldType)
        {
            var propertyName = columnMetadata.PropertyName;
            var propertyAccess = Expression.Property(entityVar, propertyName);// 生成：entity.Id

            // 创建列值读取表达式（策略分派入口：列转换器/JSON/全局转换器/强类型直读/通用兜底）
            var columnReadExpr = ColumnReadExpressionBuilder.CreateColumnReadExpression(
                readerParam, columnIndex, columnMetadata, fieldType);

            // 根据 DBNull 处理策略（元数据构建期已解析）生成 NULL 分支
            var dbNullHandling = columnMetadata.DbNullHandling;
            switch (dbNullHandling)
            {
                case DbNullHandling.ThrowException:
                    {
                        // 遇 NULL 抛 InvalidCastException，生成：if (reader.IsDBNull(i)) throw new InvalidCastException(...); else entity.Prop = read
                        var isDbNullCall = ColumnReadExpressionBuilder.CreateIsDbNullCheck(readerParam, columnIndex);
                        var throwExpr = ColumnReadExpressionBuilder.CreateThrowInvalidCastExceptionExpression($"{entityVar.Type}.{propertyName}");
                        var assignExpr = Expression.Assign(propertyAccess, columnReadExpr);
                        return Expression.IfThenElse(isDbNullCall, throwExpr, assignExpr);
                    }
                case DbNullHandling.SkipAssignment:
                    {
                        // 遇 NULL 跳过赋值，生成：if (!reader.IsDBNull(i)) entity.Prop = read
                        var isDbNullCall = ColumnReadExpressionBuilder.CreateIsDbNullCheck(readerParam, columnIndex);
                        var assignExpr = Expression.Assign(propertyAccess, columnReadExpr);
                        return Expression.IfThen(Expression.Not(isDbNullCall), assignExpr);
                    }
                case DbNullHandling.ProviderException:
                    {
                        // 不查 NULL 直接赋值，NULL 由读取通道决定失败形态，生成：entity.Prop = read
                        // reader.GetValue 通道提供程序本身不抛错，是否异常取决于后续转换链（兜底链对非可空值类型抛框架异常，引用类型静默赋 null）
                        return Expression.Assign(propertyAccess, columnReadExpr);
                    }
                default:
                    throw new NotSupportedException($"不支持的 DbNullHandling 值 {dbNullHandling}。");
            }
        }
    }
}
