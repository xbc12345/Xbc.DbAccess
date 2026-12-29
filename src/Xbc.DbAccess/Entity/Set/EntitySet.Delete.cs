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
            if (entityMetadata.ConcurrencyToken != null)
                return await DeleteRangeRowByRowAsync(entityList, cancellationToken).ConfigureAwait(false);

            // 每行只占 1 个参数，一批装得下就不用事务
            if (entityList.Count <= sqlDialect.MaxParameterCount)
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
        /// 按主键等值删除实体行，配置并发令牌列时 WHERE 附带旧令牌条件，0 行命中即抛 <see cref="DbConcurrencyException"/>。
        /// </summary>
        private async Task<int> DeleteEntityAsync(T entity, CancellationToken cancellationToken)
        {
            var sql = BuildDeleteSql(entity, out var parameters, out _, out _);
            var affectedRows = await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            ThrowIfConcurrencyConflict(affectedRows);
            return affectedRows;
        }

        /// <summary>
        /// 事务内逐条删除实体并校验令牌，任一行 0 命中即抛 <see cref="DbConcurrencyException"/>。
        /// </summary>
        private async Task<int> DeleteRangeRowByRowAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            using (var deleteCommand = dbAccess.CreateReusableCommand())
            {
                // DELETE 语句与参数骨架首行构建一次，行间仅重绑主键与旧令牌值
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
            int maxRowsPerBatch = sqlDialect.MaxParameterCount;
            int totalAffectedRows = 0;

            for (int i = 0; i < entities.Count; i += maxRowsPerBatch)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var batchEntities = entities.Skip(i).Take(maxRowsPerBatch);
                var sql = BuildBatchDeleteSql(batchEntities, out var parameters);
                totalAffectedRows += await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            }

            return totalAffectedRows;
        }

        /// <inheritdoc/>
        public Task<int> DeleteAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(predicate, nameof(predicate));

            var whereClauseTranslation = TranslatePredicate(predicate, new ParameterNameAllocator());
            var sb = new StringBuilder();
            sb.AppendLine($"DELETE FROM {quotedTableName}");
            sb.AppendLine($"WHERE {whereClauseTranslation.WhereClause}");
            return dbAccess.ExecuteNonQueryAsync(sb.ToString(), whereClauseTranslation.Parameters.ToArray(), cancellationToken);
        }
        #endregion

        #region DELETE 语句
        /// <summary>
        /// 构建删除实体的 SQL 语句，WHERE 含主键等值条件，配置并发令牌列时附带旧令牌等值条件。
        /// </summary>
        private string BuildDeleteSql(T entity, out DbParameter[] parameters, out DbParameter pkParameter, out DbParameter tokenParameter)
        {
            var allocator = new ParameterNameAllocator();
            var whereConditions = new List<string>();
            var parameterList = new List<DbParameter>();

            whereConditions.Add(BuildPrimaryKeyCondition(entity, allocator, out pkParameter));
            parameterList.Add(pkParameter);

            // 乐观并发，WHERE 附带旧令牌等值条件
            if (entityMetadata.ConcurrencyToken != null)
            {
                whereConditions.Add(BuildConcurrencyTokenCondition(entity, allocator, out tokenParameter));
                parameterList.Add(tokenParameter);
            }
            else
            {
                tokenParameter = null;
            }

            parameters = parameterList.ToArray();

            // DELETE FROM 表名 
            // WHERE 主键 = @主键 [AND 令牌 = @令牌_Old]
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

            // DELETE FROM 表名 
            // WHERE 主键 IN (@主键_0, @主键_1, ...)
            var sb = new StringBuilder();
            sb.AppendLine($"DELETE FROM {quotedTableName}");
            sb.AppendLine($"WHERE {quotedPrimaryKey} IN ({string.Join(", ", parameterNames)})");
            return sb.ToString();
        }
        #endregion
    }
}
