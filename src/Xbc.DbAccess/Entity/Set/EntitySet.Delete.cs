using System.Data.Common;
using System.Linq.Expressions;
using System.Text;

namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// 实体删除操作（单条/批量/条件）与 DELETE 语句构建。
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        #region 删除操作
        /// <inheritdoc/>
        public Task<int> DeleteAsync(T entity, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(entity, nameof(entity));

            ThrowIfNoPrimaryKey();
            return DeleteEntityAsync(entity, cancellationToken);
        }

        /// <inheritdoc/>
        public async Task<int> DeleteRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
        {
            var entityList = Guard.ToValidatedList(entities, nameof(entities));
            ThrowIfNoPrimaryKey();

            // 单实体无需事务，一条 DELETE 语句天然原子
            if (entityList.Count == 1)
                return await DeleteEntityAsync(entityList[0], cancellationToken).ConfigureAwait(false);

            // 配置了令牌列时 IN 删除没法逐行校验令牌，退化为逐条删除
            if (entityMetadata.ConcurrencyTokenColumn != null)
                return await DeleteRangeWithConcurrencyTokenAsync(entityList, cancellationToken).ConfigureAwait(false);

            // 每行只占 1 个参数，一批装得下就不用事务
            if (entityList.Count <= maxKeysPerInClauseBatch)
                return await DeleteBatchAsync(entityList, cancellationToken).ConfigureAwait(false);

            // 需要分批，使用事务保证原子性
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                var affectedRows = await DeleteBatchAsync(entityList, cancellationToken).ConfigureAwait(false);
                transaction.Commit();
                return affectedRows;
            }
        }

        /// <summary>
        /// 删除实体行（按主键匹配），配置并发令牌列且 0 行命中时（行不存在或令牌已被并发修改）抛 <see cref="DbConcurrencyException"/>。
        /// </summary>
        private async Task<int> DeleteEntityAsync(T entity, CancellationToken cancellationToken)
        {
            var sql = BuildDeleteSql(entity, out var parameters, out _, out _);
            var affectedRows = await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

            // 配置了并发令牌时影响行数为 0 即并发冲突，显式抛出
            ThrowIfConcurrencyConflict(affectedRows);
            return affectedRows;
        }

        /// <summary>
        /// 配置并发令牌列时的批量删除路径（IN 删除无法逐行校验令牌）：事务内逐条删除并逐行校验，任一冲突抛 <see cref="DbConcurrencyException"/>。
        /// <para>DELETE 语句与参数骨架首行构建一次，行间仅重绑主键与旧令牌参数，经命令租约复用 DbCommand。</para>
        /// </summary>
        private async Task<int> DeleteRangeWithConcurrencyTokenAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            using (var deleteCommand = dbAccess.CreateReusableCommand())
            {
                // 令牌配置为实体级恒定，DELETE 语句与参数骨架首行构建一次，行间仅重绑主键与旧令牌值
                var sql = BuildDeleteSql(entities[0], out var parameters, out var pkParameter, out var tokenParameter);
                int totalAffectedRows = 0;

                foreach (var entity in entities)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // 重新绑定主键参数值
                    RebindValue(pkParameter, entityMetadata.PrimaryKey, entity);

                    // 重新绑定令牌参数值
                    if (tokenParameter != null)
                        tokenParameter.Value = GetRequiredConcurrencyToken(entity);

                    var affectedRows = await ExecuteNonQueryAsync(sql, parameters, deleteCommand, cancellationToken).ConfigureAwait(false);
                    ThrowIfConcurrencyConflict(affectedRows);
                    totalAffectedRows += affectedRows;
                }

                transaction.Commit();
                return totalAffectedRows;
            }
        }

        /// <summary>
        /// 按参数数量限制自动分批执行批量删除（使用 IN 子句）。
        /// </summary>
        private async Task<int> DeleteBatchAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            // DELETE 每行仅需 1 个主键参数，分批上限即数据库参数数量上限
            int maxRowsPerBatch = maxKeysPerInClauseBatch;
            int totalAffectedRows = 0;

            for (int i = 0; i < entities.Count; i += maxRowsPerBatch)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int count = Math.Min(maxRowsPerBatch, entities.Count - i);
                var batchEntities = entities.Skip(i).Take(count);
                var sql = BuildBatchDeleteSql(batchEntities, out var parameters);
                totalAffectedRows += await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            }

            return totalAffectedRows;
        }

        /// <inheritdoc/>
        public Task<int> DeleteAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(predicate, nameof(predicate));

            var translation = TranslatePredicate(predicate, new ParameterNameAllocator());
            var sb = new StringBuilder();
            sb.AppendLine($"DELETE FROM {quotedTableName}");
            sb.AppendLine($"WHERE {translation.WhereClause}");
            return dbAccess.ExecuteNonQueryAsync(sb.ToString(), translation.Parameters.ToArray(), cancellationToken);
        }
        #endregion

        #region DELETE 语句
        /// <summary>
        /// 构建删除实体的 SQL 语句。配置并发令牌列时，WHERE 在主键条件外附带旧令牌等值条件。
        /// </summary>
        /// <param name="entity">实体实例（批量路径首行，参数骨架按其值创建、行间重绑）。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="pkParameter">主键等值参数，供模板路径行间重绑主键值。</param>
        /// <param name="tokenParameter">旧令牌等值参数，未配置并发令牌列时为 null。</param>
        private string BuildDeleteSql(T entity, out DbParameter[] parameters, out DbParameter pkParameter, out DbParameter tokenParameter)
        {
            var allocator = new ParameterNameAllocator();
            var whereConditions = new List<string>();
            var parameterList = new List<DbParameter>();

            // WHERE 条件由主键等值与令牌等值（配置并发令牌时）组成
            whereConditions.Add(BuildPrimaryKeyCondition(entity, allocator, out pkParameter));
            parameterList.Add(pkParameter);

            // 乐观并发，WHERE 附带旧令牌等值条件（旧令牌由构建方法内从实体读取）
            if (entityMetadata.ConcurrencyTokenColumn != null)
            {
                whereConditions.Add(BuildConcurrencyTokenCondition(entity, allocator, out tokenParameter));
                parameterList.Add(tokenParameter);
            }
            else
            {
                tokenParameter = null;
            }

            parameters = parameterList.ToArray();

            // DELETE FROM 表名 WHERE 主键 = @主键 [AND 令牌 = @令牌_Old]
            var sb = new StringBuilder();
            sb.AppendLine($"DELETE FROM {quotedTableName}");
            sb.AppendLine($"WHERE {string.Join(" AND ", whereConditions)}");
            return sb.ToString();
        }

        /// <summary>
        /// 构建批量删除实体的 SQL 语句。
        /// </summary>
        private string BuildBatchDeleteSql(IEnumerable<T> entities, out DbParameter[] parameters)
        {
            var allocator = new ParameterNameAllocator();
            var parameterNames = new List<string>();
            var parameterList = new List<DbParameter>();
            var pk = entityMetadata.PrimaryKey;

            // 参数名以批次内行号组合（如 @Id_0），满批次 SQL 文本相同利于计划缓存
            int i = 0;
            foreach (var entity in entities)
            {
                var p = pk.CreateParameterForEntity(parameterBuilder, allocator.Allocate(pk.ColumnName, i), entity);
                parameterNames.Add(p.ParameterName);
                parameterList.Add(p);
                i++;
            }

            parameters = parameterList.ToArray();

            // DELETE FROM 表名 WHERE 主键 IN (...)
            var sb = new StringBuilder();
            sb.AppendLine($"DELETE FROM {quotedTableName}");
            sb.AppendLine($"WHERE {quotedPrimaryKeyColumnName} IN ({string.Join(", ", parameterNames)})");
            return sb.ToString();
        }
        #endregion
    }
}
