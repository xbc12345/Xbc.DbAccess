using System.Collections;
using System.Data.Common;
using System.Linq.Expressions;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// <see cref="IEntitySet{T}"/> 的实现类，按实体元数据自动生成 INSERT/UPDATE/DELETE SQL。
    /// <para>按职责拆分为多个 partial 文件，EntitySet.cs 承载构造、通用辅助与导航键列同步。</para>
    /// </summary>
    internal sealed partial class EntitySet<T> : IEntitySet<T> where T : class
    {
        private readonly IDbAccess dbAccess;
        private readonly IDbParameterBuilder parameterBuilder;
        private readonly ISqlBuilder sqlBuilder;
        private readonly ISqlDialect sqlDialect;
        private readonly EntityMetadata entityMetadata;
        private readonly string quotedTableName;// 方言转义后的表名
        private readonly string quotedPrimaryKey;// 方言转义后的主键列名，无主键实体为 null
        private readonly List<string> quotedColumnNames;// 方言转义后的全部映射列名清单，SELECT 显式列清单复用
        private readonly int maxRowsPerInsertBatch;// 多值插入每批最大行数

        public EntitySet(IDbAccess dbAccess)
        {
            this.dbAccess = dbAccess;
            parameterBuilder = dbAccess.ProviderFactory.ParameterBuilder;
            sqlBuilder = dbAccess.ProviderFactory.SqlBuilder;
            sqlDialect = dbAccess.ProviderFactory.SqlDialect;
            entityMetadata = EntityMetadataCache.GetMetadata(typeof(T));
            quotedTableName = sqlDialect.QuoteTableName(entityMetadata.Schema, entityMetadata.TableName);
            quotedPrimaryKey = entityMetadata.PrimaryKey != null
                ? sqlDialect.QuoteIdentifier(entityMetadata.PrimaryKey.ColumnName)
                : null;

            // 列集合随实体类型恒定，构造时固化引用名清单，查询按方言复用（列随实体类型不变、方言随实例不变）
            quotedColumnNames = entityMetadata.GetQuotedColumnNames(sqlDialect);
            maxRowsPerInsertBatch = sqlDialect.GetMaxRowsPerInsertBatch(entityMetadata.Columns.Count(c => !c.IsIdentity));
        }

        #region 通用方法
        /// <summary>
        /// 检查实体是否有主键列，若没有则抛出 <see cref="InvalidOperationException"/> 异常。
        /// </summary>
        private void ThrowIfNoPrimaryKey()
        {
            if (entityMetadata.PrimaryKey == null)
                throw new InvalidOperationException($"实体类型 '{typeof(T)}' 未定义主键列，无法执行操作。");
        }

        /// <summary>
        /// 构建实体主键的等值条件片段（如 <c>[Id] = @Id</c>），调用方须已确认实体配置了主键列。
        /// </summary>
        private string BuildPrimaryKeyCondition(T entity, ParameterNameAllocator allocator, out DbParameter pkParameter)
        {
            pkParameter = entityMetadata.PrimaryKey.CreateParameterForEntity(parameterBuilder, allocator, entity);
            return $"{quotedPrimaryKey} = {pkParameter.ParameterName}";
        }

        /// <summary>
        /// 翻译谓词表达式为 WHERE 条件片段与参数清单。
        /// </summary>
        private WhereClauseTranslation TranslatePredicate(Expression<Func<T, bool>> predicate, ParameterNameAllocator allocator)
        {
            var translator = new WhereClauseTranslator(entityMetadata, sqlDialect, parameterBuilder, allocator);
            return translator.Translate(predicate);
        }

        /// <summary>
        /// 经可复用命令租约执行非查询 SQL，租约为 null 时回退至数据库访问接口执行。
        /// </summary>
        private Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters, ReusableCommand reusableCommand, CancellationToken cancellationToken)
        {
            return reusableCommand != null
                ? reusableCommand.ExecuteNonQueryAsync(sql, parameters, cancellationToken)
                : dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken);
        }

        /// <summary>
        /// 经可复用命令租约执行标量查询 SQL，租约为 null 时回退至数据库访问接口执行。
        /// </summary>
        private Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters, ReusableCommand reusableCommand, CancellationToken cancellationToken)
        {
            return reusableCommand != null
                ? reusableCommand.ExecuteScalarAsync(sql, parameters, cancellationToken)
                : dbAccess.ExecuteScalarAsync(sql, parameters, cancellationToken);
        }

        /// <summary>
        /// 将实体列值经参数归一化后赋给参数，供批量路径行间重绑复用 DbParameter 实例。
        /// </summary>
        private void RebindValue(DbParameter parameter, ColumnMetadata column, T entity)
        {
            parameter.Value = parameterBuilder.NormalizeDbValue(column.GetValueForDb(entity));
        }
        #endregion

        #region 导航同步
        /// <summary>
        /// 将 1:1 引用的键值同步到导航两端（纯内存同步）：本方键列为默认值时由对方键值回填，本方有值时以本方为准（不一致输出警告）；
        /// 共享主键模式（本方键列为主键）下本方有值而对方键列为默认值时，反向回填对方键列。
        /// </summary>
        private void SyncOneToOneKeys(T entity)
        {
            if (entityMetadata.Navigations == null || entityMetadata.Navigations.Count == 0)
                return;

            foreach (var nav in entityMetadata.Navigations)
            {
                if (nav.NavigationType != NavigationType.OneToOne)
                    continue;

                var otherEntity = nav.GetValue(entity);// 导航属性值，1:1 引用，对方实体对象
                if (otherEntity == null)
                    continue;

                var thisKey = nav.ThisKeyColumn;                            // 本方键列
                var otherKey = nav.OtherKeyColumn;                          // 对方键列
                var thisKeyValue = thisKey.GetValue(entity);
                var otherKeyValue = otherKey.GetValue(otherEntity);
                var hasThisKeyValue = !thisKey.IsDefaultValue(entity);      // 本方键列已有有效值
                var hasOtherKeyValue = !otherKey.IsDefaultValue(otherEntity);  // 对方键列已有有效值

                // 共享主键模式（本方键列为主键），本方有值而对方键列为默认值时反向回填，避免对方以默认主键入库后装配断裂；
                // 常规模式的反向回填等于框架写对方主键，不执行（风险操作）
                if (thisKey.IsPrimaryKey && hasThisKeyValue && !hasOtherKeyValue)
                {
                    otherKey.SetValue(otherEntity, thisKeyValue);
                    continue;
                }

                // 对方键值为默认值时无事可做
                if (!hasOtherKeyValue)
                    continue;

                // 本方键列已有有效值时以本方为准（覆盖会静默回滚用户修改），键值不一致时输出诊断警告
                if (hasThisKeyValue)
                {
                    if (!Equals(thisKeyValue, otherKeyValue))
                    {
                        DbAccessDiagnosticLog.Warn(nameof(EntitySet<T>),
                            "1:1 引用导航 '{NavigationProperty}' 的两端键值不一致，本方键值 '{ThisKeyValue}'，对方键值 '{OtherKeyValue}'，以本方为准。",
                            nav.PropertyName, thisKeyValue, otherKeyValue);
                    }

                    continue;
                }

                // 本方键列为默认值（未设置），由引用回填
                thisKey.SetValue(entity, otherKeyValue);
            }
        }

        /// <summary>
        /// 将本方键值同步到 1:N 集合导航中每个对方实体的键列（纯内存同步）：对方键列为默认值时由本方键值回填，已有值时以对方键列为准（不一致输出警告）。
        /// </summary>
        private void SyncOneToManyKeys(T entity)
        {
            if (entityMetadata.Navigations == null || entityMetadata.Navigations.Count == 0)
                return;

            foreach (var nav in entityMetadata.Navigations)
            {
                if (nav.NavigationType != NavigationType.OneToMany)
                    continue;

                var otherEntities = nav.GetValue(entity);// 导航属性值，1:N 集合，对方实体集合
                if (otherEntities == null)
                    continue;

                var thisKey = nav.ThisKeyColumn;                            // 本方键列
                var otherKey = nav.OtherKeyColumn;                          // 对方键列
                var thisKeyValue = thisKey.GetValue(entity);
                var hasThisKeyValue = !thisKey.IsDefaultValue(entity);      // 本方键列已有有效值
                if (!hasThisKeyValue)
                    continue;

                foreach (var otherEntity in (IEnumerable)otherEntities)
                {
                    if (otherEntity == null)
                        continue;

                    var otherKeyValue = otherKey.GetValue(otherEntity);
                    var hasOtherKeyValue = !otherKey.IsDefaultValue(otherEntity); // 对方键列已有有效值

                    // 对方键列已有有效值时以对方为准（覆盖会静默回滚用户修改），键值不一致时输出诊断警告
                    if (hasOtherKeyValue)
                    {
                        if (!Equals(otherKeyValue, thisKeyValue))
                        {
                            DbAccessDiagnosticLog.Warn(nameof(EntitySet<T>),
                                "1:N 集合导航 '{NavigationProperty}' 的两端键值不一致，本方键值 '{ThisKeyValue}'，对方键值 '{OtherKeyValue}'，以对方键列为准。",
                                nav.PropertyName, thisKeyValue, otherKeyValue);
                        }

                        continue;
                    }

                    // 对方键列为默认值，由本方键值回填
                    otherKey.SetValue(otherEntity, thisKeyValue);
                }
            }
        }
        #endregion
    }
}
