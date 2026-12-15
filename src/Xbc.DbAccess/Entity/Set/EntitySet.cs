using System.Collections;
using System.Data.Common;
using System.Linq.Expressions;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// <see cref="IEntitySet{T}"/> 的实现类，按实体元数据自动生成 INSERT/UPDATE/DELETE SQL。
    /// <para>按职责拆分为多个 partial 文件，本文件承载构造、通用辅助与导航键列同步。</para>
    /// </summary>
    /// <typeparam name="T">实体类型。</typeparam>
    internal sealed partial class EntitySet<T> : IEntitySet<T> where T : class
    {
        private readonly IDbAccess dbAccess;
        private readonly IDbParameterBuilder parameterBuilder;
        private readonly ISqlBuilder sqlBuilder;
        private readonly ISqlDialect sqlDialect;
        private readonly EntityMetadata entityMetadata;
        private readonly string quotedTableName;// 方言转义后的表名
        private readonly string quotedPrimaryKeyColumnName;// 方言转义后的主键列名，无主键实体为 null
        private readonly List<string> quotedColumnNames;// 方言转义后的全部映射列名清单，SELECT 显式列清单复用
        private readonly int maxRowsPerInsertBatch;// 多值插入每批最大行数
        private readonly int maxKeysPerInClauseBatch;// IN 子句批量删除每批最大键数

        /// <summary>
        /// 初始化实体集合。
        /// </summary>
        /// <param name="dbAccess">数据库访问接口。</param>
        public EntitySet(IDbAccess dbAccess)
        {
            this.dbAccess = dbAccess ?? throw new ArgumentNullException(nameof(dbAccess));

            parameterBuilder = dbAccess.ProviderFactory.ParameterBuilder;
            sqlBuilder = dbAccess.ProviderFactory.SqlBuilder;
            sqlDialect = dbAccess.ProviderFactory.SqlDialect;
            entityMetadata = EntityMetadataCache.GetMetadata(typeof(T));
            quotedTableName = sqlDialect.QuoteTableName(entityMetadata.Schema, entityMetadata.TableName);
            quotedPrimaryKeyColumnName = entityMetadata.PrimaryKey != null
                ? sqlDialect.QuoteIdentifier(entityMetadata.PrimaryKey.ColumnName)
                : null;

            // 列集合随实体类型恒定，构造时固化引用名清单，查询按方言复用（列随实体类型不变、方言随实例不变）
            quotedColumnNames = entityMetadata.GetQuotedColumnNames(sqlDialect);
            maxRowsPerInsertBatch = sqlDialect.GetMaxRowsPerInsertBatch(entityMetadata.Columns.Count(c => !c.IsIdentity));
            maxKeysPerInClauseBatch = sqlDialect.GetMaxKeysPerInClauseBatch();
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
        /// 构建实体主键的等值条件片段（如 <c>[Id] = @Id</c>），参数名经 allocator 分配，与同语句其他参数互不冲突。
        /// </summary>
        /// <param name="entity">实体实例。</param>
        /// <param name="allocator">参数名分配器。</param>
        /// <param name="pkParameter">主键等值参数，由调用方追加进参数组。</param>
        private string BuildPrimaryKeyCondition(T entity, ParameterNameAllocator allocator, out DbParameter pkParameter)
        {
            var pk = entityMetadata.PrimaryKey;
            pkParameter = pk.CreateParameterForEntity(parameterBuilder, allocator, entity);
            return $"{quotedPrimaryKeyColumnName} = {pkParameter.ParameterName}";
        }

        /// <summary>
        /// 翻译谓词表达式为 WHERE 条件片段与参数清单（查询、聚合与条件写路径的共享入口）。
        /// </summary>
        private WhereClauseTranslation TranslatePredicate(Expression<Func<T, bool>> predicate, ParameterNameAllocator allocator)
        {
            var translator = new WhereClauseTranslator(entityMetadata, sqlDialect, parameterBuilder, allocator);
            return translator.Translate(predicate);
        }

        /// <summary>
        /// 经可复用命令租约执行非查询 SQL（租约为 null 时直接经数据库访问接口执行），供各写路径批量逐条场景复用命令。
        /// </summary>
        private Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters, ReusableCommand reusableCommand, CancellationToken cancellationToken)
        {
            return reusableCommand != null
                ? reusableCommand.ExecuteNonQueryAsync(sql, parameters, cancellationToken)
                : dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken);
        }

        /// <summary>
        /// 经可复用命令租约执行标量查询 SQL（租约为 null 时直接经数据库访问接口执行），供各写路径批量逐条场景复用命令。
        /// </summary>
        private Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters, ReusableCommand reusableCommand, CancellationToken cancellationToken)
        {
            return reusableCommand != null
                ? reusableCommand.ExecuteScalarAsync(sql, parameters, cancellationToken)
                : dbAccess.ExecuteScalarAsync(sql, parameters, cancellationToken);
        }

        /// <summary>
        /// 将实体的列值经方言归一化后写入参数（行间重绑的统一入口），转换与 DbType 语义随每次赋值执行。
        /// </summary>
        private void RebindValue(DbParameter parameter, ColumnMetadata column, T entity)
        {
            parameter.Value = parameterBuilder.NormalizeDbValue(column.GetValueForDb(entity));
        }
        #endregion

        #region 导航同步
        /// <summary>
        /// 将 1:1 引用的键值同步到导航两端（纯内存同步，不查库、不递归、不自动入库对方实体），本方键列为默认值时由对方键值回填；
        /// 共享主键模式（本方键列为主键）下本方有值而对方键列为默认值时反向回填对方键列；
        /// 两端已有有效值时以本方为准（键值不一致时输出诊断警告）。
        /// </summary>
        private void SyncOneToOneForeignKeys(T entity)
        {
            if (entityMetadata.Navigations == null || entityMetadata.Navigations.Count == 0)
                return;

            foreach (var nav in entityMetadata.Navigations)
            {
                if (nav.NavigationType != NavigationType.OneToOne)
                    continue;

                // 导航属性值
                var navValue = nav.GetValue(entity);
                if (navValue == null)
                    continue;

                var thisKey = nav.ThisKeyColumn;                            // 本方键列
                var thisKeyValue = thisKey.GetValue(entity);
                var otherKey = nav.OtherKeyColumn;                          // 对方键列
                var otherKeyValue = otherKey.GetValue(navValue);

                var hasThisKeyValue = !thisKey.IsDefaultValue(entity);      // 本方键列已有有效值
                var hasOtherKeyValue = !otherKey.IsDefaultValue(navValue);  // 对方键列已有有效值

                // 共享主键模式（本方键列为主键），本方有值而对方键列为默认值时反向回填，避免对方以默认主键入库后装配断裂；
                // 常规模式的反向回填等于框架写对方主键，不执行（风险操作）
                if (thisKey.IsPrimaryKey && hasThisKeyValue && !hasOtherKeyValue)
                {
                    otherKey.SetValue(navValue, thisKeyValue);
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
                            "1:1 引用导航属性 '{NavigationProperty}' 的两端键值不一致，本方 '{EntityType}.{ThisKeyColumn}' 值 '{ThisKeyValue}'，对方键值 '{OtherKeyValue}'，以本方为准（引用可能已过期）。",
                            nav.PropertyName, entity.GetType().ToString(), thisKey.ColumnName, thisKeyValue, otherKeyValue);
                    }

                    continue;
                }

                // 本方键列为默认值（未设置），由引用回填
                thisKey.SetValue(entity, otherKeyValue);
            }
        }

        /// <summary>
        /// 将本方键值同步到已赋值的 1:N 集合导航中每个对方实体的键列（纯内存同步，不查库、不递归、不自动入库对方实体），
        /// 对方键列为默认值时由本方键值回填，已有值时以对方键列为准（键值不一致时输出诊断警告）。
        /// <para>对方实体的入库由调用方负责，须在本方实体插入完成后调用（自增主键插入后才回填有效值）。</para>
        /// </summary>
        private void SyncOneToManyForeignKeys(T entity)
        {
            if (entityMetadata.Navigations == null || entityMetadata.Navigations.Count == 0)
                return;

            foreach (var nav in entityMetadata.Navigations)
            {
                if (nav.NavigationType != NavigationType.OneToMany)
                    continue;

                var thisKey = nav.ThisKeyColumn;                            // 本方键列
                var thisKeyValue = thisKey.GetValue(entity);
                var hasThisKeyValue = !thisKey.IsDefaultValue(entity);      // 本方键列已有有效值
                if (!hasThisKeyValue)
                    continue;

                var collectionValue = nav.GetValue(entity);
                if (collectionValue == null)
                    continue;

                var otherKey = nav.OtherKeyColumn;                          // 对方键列
                foreach (var child in (IEnumerable)collectionValue)
                {
                    if (child == null)
                        continue;

                    var otherKeyValue = otherKey.GetValue(child);
                    var hasOtherKeyValue = !otherKey.IsDefaultValue(child); // 对方键列已有有效值
                    if (!hasOtherKeyValue)
                    {
                        otherKey.SetValue(child, thisKeyValue);
                        continue;
                    }

                    if (!Equals(otherKeyValue, thisKeyValue))
                        DbAccessDiagnosticLog.Warn(nameof(EntitySet<T>),
                            "1:N 集合导航 '{NavigationProperty}' 的两端键值不一致，对方 '{OtherEntityType}.{OtherKeyColumn}' 值 '{OtherKeyValue}'，本方 '{ThisEntityType}' 键值 '{ThisKeyValue}'，以对方键列为准（该实体可能已挪出本集合）。",
                            nav.PropertyName, child.GetType().ToString(), otherKey.ColumnName, otherKeyValue, entity.GetType().ToString(), thisKeyValue);
                }
            }
        }
        #endregion
    }
}
