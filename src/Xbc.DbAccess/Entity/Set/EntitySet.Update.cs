using System.Data.Common;
using System.Linq.Expressions;
using System.Text;

namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// 实体更新操作（单条/批量/条件）与 UPDATE 语句构建。
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        #region 更新操作
        /// <inheritdoc/>
        public Task<int> UpdateAsync(T entity, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(entity, nameof(entity));

            ThrowIfNoPrimaryKey();
            return UpdateEntityAsync(entity, cancellationToken);
        }

        /// <inheritdoc/>
        public async Task<int> UpdateRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
        {
            var entityList = Guard.ToValidatedList(entities, nameof(entities));
            ThrowIfNoPrimaryKey();

            // 单实体无需事务，一条 UPDATE 语句天然原子
            if (entityList.Count == 1)
                return await UpdateEntityAsync(entityList[0], cancellationToken).ConfigureAwait(false);

            // 批量在事务中执行，任一实体更新失败（含并发冲突）时整体回滚
            return await UpdateBatchAsync(entityList, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 按主键等值更新实体行，配置并发令牌列时 SET 换发新令牌（成功后回填）、WHERE 附带旧令牌条件，0 行命中即抛 <see cref="DbConcurrencyException"/>。
        /// </summary>
        private async Task<int> UpdateEntityAsync(T entity, CancellationToken cancellationToken)
        {
            // 写入前同步 1:1 键列
            SyncOneToOneKeys(entity);

            var sql = BuildUpdateSql(entity, out var parameters, out _, out var newTokenParameter, out _);
            var affectedRows = await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

            // 配置了并发令牌且影响行数为 0 时即并发冲突，显式抛出
            ThrowIfConcurrencyConflict(affectedRows);

            // 配置令牌列时更新成功后回填新令牌，失败时实体保留旧令牌
            if (newTokenParameter != null)
                entityMetadata.ConcurrencyToken?.SetValue(entity, newTokenParameter.Value);

            // 写入完成后同步 1:N 键列
            SyncOneToManyKeys(entity);
            return affectedRows;
        }

        /// <summary>
        /// 事务内逐条更新实体并校验令牌，任一行 0 命中即抛 <see cref="DbConcurrencyException"/>，回滚后恢复已回填实体的旧令牌。
        /// </summary>
        private async Task<int> UpdateBatchAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            using (var updateCommand = dbAccess.CreateReusableCommand())
            {
                // 语句与参数骨架首行构建一次（SQL 文本与参数对象跨行恒定），行间重绑列值与新旧令牌
                var sql = BuildUpdateSql(entities[0], out var parameters, out var boundColumns,
                    out var newTokenParameter, out var oldTokenParameter);

                // 记录各实体旧令牌，任一失败整体回滚后恢复，避免已回填的新令牌与数据库旧令牌不一致导致后续更新误报冲突
                var tokenColumn = entityMetadata.ConcurrencyToken;
                var tokenRollbacks = tokenColumn != null ? new List<KeyValuePair<T, byte[]>>() : null;

                try
                {
                    int totalAffectedRows = 0;
                    foreach (var entity in entities)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        // 写入前同步 1:1 键列
                        SyncOneToOneKeys(entity);

                        // 列值重绑（SET 列与 WHERE 主键）
                        for (int i = 0; i < boundColumns.Length; i++)
                        {
                            RebindValue(parameters[i], boundColumns[i], entity);
                        }

                        // 换发新令牌并记录旧令牌
                        byte[] newToken = null;
                        if (tokenColumn != null)
                        {
                            var oldToken = GetRequiredConcurrencyToken(entity);
                            tokenRollbacks.Add(new KeyValuePair<T, byte[]>(entity, oldToken));
                            oldTokenParameter.Value = oldToken;

                            newToken = GenerateConcurrencyToken();
                            newTokenParameter.Value = newToken;
                        }

                        var affectedRows = await ExecuteNonQueryAsync(sql, parameters, updateCommand, cancellationToken).ConfigureAwait(false);
                        ThrowIfConcurrencyConflict(affectedRows);
                        totalAffectedRows += affectedRows;

                        // 更新成功后回填新令牌，失败时实体保留旧令牌
                        if (newToken != null)
                            tokenColumn.SetValue(entity, newToken);

                        // 写入完成后同步 1:N 键列
                        SyncOneToManyKeys(entity);
                    }

                    transaction.Commit();
                    return totalAffectedRows;
                }
                catch
                {
                    // 事务由 Dispose 回滚，恢复已处理实体的旧令牌，使内存状态与回滚后的数据库一致
                    if (tokenRollbacks != null)
                    {
                        // 倒序恢复，同一实体重复出现时首次记录的原始令牌最后落地，终态为数据库回滚后的真实令牌
                        for (int i = tokenRollbacks.Count - 1; i >= 0; i--)
                        {
                            var entry = tokenRollbacks[i];
                            tokenColumn.SetValue(entry.Key, entry.Value);
                        }
                    }

                    throw;
                }
            }
        }
        #endregion

        #region 按条件更新
        /// <inheritdoc/>
        public Task<int> UpdateAsync<TValues>(Expression<Func<T, TValues>> assignment, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(assignment, nameof(assignment));
            Guard.ThrowIfNull(predicate, nameof(predicate));

            // SET 与 WHERE 共享参数名分配器，避免同名列参数重名
            var allocator = new ParameterNameAllocator();
            var setClauses = SetClauseTranslator.Translate(assignment, entityMetadata);
            var assignments = new List<string>(setClauses.Count);
            var parameterList = new List<DbParameter>(setClauses.Count);

            // 只更新赋值表达式指定的列
            foreach (var set in setClauses)
            {
                var p = set.Column.CreateParameterForProperty(parameterBuilder, allocator, set.Value);
                assignments.Add($"{sqlDialect.QuoteIdentifier(set.Column.ColumnName)} = {p.ParameterName}");
                parameterList.Add(p);
            }

            // 条件更新同样换发新令牌进 SET，旧令牌失效使旧版本持有者在后续操作中检出冲突
            var tokenColumn = entityMetadata.ConcurrencyToken;
            if (tokenColumn != null)
            {
                var p = tokenColumn.CreateParameterForDbValue(parameterBuilder, allocator, GenerateConcurrencyToken());
                assignments.Add($"{sqlDialect.QuoteIdentifier(tokenColumn.ColumnName)} = {p.ParameterName}");
                parameterList.Add(p);
            }

            var whereClauseTranslation = TranslatePredicate(predicate, allocator);
            parameterList.AddRange(whereClauseTranslation.Parameters);

            var sb = new StringBuilder();
            sb.AppendLine($"UPDATE {quotedTableName}");
            sb.AppendLine("SET");
            sb.AppendLine($"    {string.Join($",{Environment.NewLine}    ", assignments)}");
            sb.AppendLine("WHERE");
            sb.AppendLine($"    {whereClauseTranslation.WhereClause}");
            return dbAccess.ExecuteNonQueryAsync(sb.ToString(), parameterList.ToArray(), cancellationToken);
        }
        #endregion

        #region UPDATE 语句
        /// <summary>
        /// 构建更新实体的 SQL 语句，SET 为全部非主键/自增/令牌列按值写入，配置并发令牌列时 SET 换发新令牌、WHERE 附带旧令牌等值条件。
        /// </summary>
        private string BuildUpdateSql(
            T entity,
            out DbParameter[] parameters,
            out ColumnMetadata[] boundColumns,
            out DbParameter newTokenParameter,
            out DbParameter oldTokenParameter)
        {
            // 同一语句的全部参数共享分配器，SET 列、令牌列、WHERE 主键互不冲突
            var allocator = new ParameterNameAllocator();
            var assignments = new List<string>();
            var whereConditions = new List<string>();
            var parameterList = new List<DbParameter>();
            var boundColumnList = new List<ColumnMetadata>();

            // 逐列构建 SET 子句并登记绑定清单
            foreach (var column in entityMetadata.Columns)
            {
                // 跳过主键、自增列与并发令牌列；其余列全部进入 SET 子句
                if (column.IsPrimaryKey || column.IsIdentity || column.IsConcurrencyToken)
                    continue;

                // 例如：[ColumnName] = @ColumnName
                var p = column.CreateParameterForEntity(parameterBuilder, allocator, entity);
                assignments.Add($"{sqlDialect.QuoteIdentifier(column.ColumnName)} = {p.ParameterName}");
                parameterList.Add(p);
                boundColumnList.Add(column);
            }

            // WHERE 条件：主键等值条件 + 令牌等值条件（配置并发令牌时），主键列追加进绑定清单供行间重绑
            whereConditions.Add(BuildPrimaryKeyCondition(entity, allocator, out var pkParameter));
            parameterList.Add(pkParameter);
            boundColumnList.Add(entityMetadata.PrimaryKey);

            // 乐观并发：配置令牌列时生成的新令牌进 SET，旧令牌进 WHERE（值的生成/读取内聚在两个构建方法内）
            if (entityMetadata.ConcurrencyToken != null)
            {
                assignments.Add(BuildConcurrencyTokenSetClause(allocator, out newTokenParameter));
                parameterList.Add(newTokenParameter);
                whereConditions.Add(BuildConcurrencyTokenCondition(entity, allocator, out oldTokenParameter));
                parameterList.Add(oldTokenParameter);
            }
            else
            {
                newTokenParameter = null;
                oldTokenParameter = null;
            }

            // 全部为主键、自增列或令牌列的退化场景无法生成合法的 UPDATE 语句，显式失败
            if (assignments.Count == 0)
                throw new NotSupportedException($"实体表 '{entityMetadata.TableName}' 没有可更新的列，无法构建 UPDATE 语句。");

            parameters = parameterList.ToArray();
            boundColumns = boundColumnList.ToArray();

            var sb = new StringBuilder();
            sb.AppendLine($"UPDATE {quotedTableName}");
            sb.AppendLine("SET");
            sb.AppendLine($"    {string.Join($",{Environment.NewLine}    ", assignments)}");
            sb.AppendLine("WHERE");
            sb.AppendLine($"    {string.Join(" AND ", whereConditions)}");
            return sb.ToString();
        }
        #endregion
    }
}
