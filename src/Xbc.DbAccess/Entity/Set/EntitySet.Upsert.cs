using System.Data.Common;

namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// Upsert 操作（存在则更新，不存在则插入）与 Upsert 语句构建。
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        #region Upsert 操作
        /// <inheritdoc/>
        public async Task<int> UpsertAsync(T entity, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(entity, nameof(entity));
            ThrowIfNoPrimaryKey();

            // 1:1 引用键列同步
            SyncOneToOneForeignKeys(entity);

            // 乐观并发令牌换发（无令牌列跳过）：总是生成新值设到实体上，构建语句时自然进入插入列（即更新列），
            // 插入路径成为新行初始令牌、更新路径使旧令牌失效；失败时恢复旧令牌（首次调用可能为 null）
            var tokenColumn = entityMetadata.ConcurrencyTokenColumn;
            byte[] oldToken = null;
            if (tokenColumn != null)
            {
                oldToken = tokenColumn.GetValue(entity) as byte[];
                tokenColumn.SetValue(entity, GenerateConcurrencyToken());
            }

            try
            {
                var affectedRows = await UpsertCoreAsync(entity, cancellationToken).ConfigureAwait(false);

                // 写入完成后同步 1:N 集合导航键列
                SyncOneToManyForeignKeys(entity);
                return affectedRows;
            }
            catch
            {
                // 失败恢复旧令牌，保持内存与数据库状态一致（极端情况下写入已落库则恢复值暂态不一致，Upsert 重试自愈）
                tokenColumn?.SetValue(entity, oldToken);
                throw;
            }
        }

        /// <summary>
        /// Upsert 核心执行，令牌已由调用方换发到实体、构建语句时自然取新值，按自增列形态选择执行路径（单语句直写、自增主键复用插入取回、非主键自增列按方言取回）。
        /// </summary>
        private async Task<int> UpsertCoreAsync(T entity, CancellationToken cancellationToken)
        {
            var identityColumn = entityMetadata.IdentityColumn;

            // 无自增列，或自增列带显式值（按值写入、参与冲突判定，无需回填；SQL Server 上显式值需调用方自行开启 IDENTITY_INSERT）
            if (identityColumn == null || !identityColumn.IsDefaultValue(entity))
            {
                var sql = BuildUpsertSql(entity, null, out var parameters);
                return await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            }

            // 自增主键为默认值，主键缺席冲突判定即恒为插入：复用插入路径的取回机制（规避 MERGE 不支持 RETURNING INTO 的方言限制）
            if (identityColumn.IsPrimaryKey)
                return await InsertWithIdentityAsync(entity, cancellationToken).ConfigureAwait(false);

            // 自增列非主键且需回填：按方言能力（结合引擎版本）选择自增 ID 取回方式
            var serverInfo = await dbAccess.Factory.GetServerInfoAsync().ConfigureAwait(false);
            var mode = sqlDialect.InsertIdentity.GetInsertIdentityMode(serverInfo);
            var quotedIdentityColumn = sqlDialect.QuoteIdentifier(identityColumn.ColumnName);
            int affectedRows;

            if (mode == InsertIdentityMode.OutputClause)
            {
                // RETURNING/MERGE OUTPUT 以结果集单语句取回，无需事务
                var sql = BuildUpsertSql(entity, quotedIdentityColumn, out var parameters);
                var id = await dbAccess.ExecuteScalarAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
                identityColumn.BackfillIdentity(entity, id);
                affectedRows = 1;
            }
            else
            {
                // 无取回子句的方言（Oracle 的 MERGE、MySQL 的 ON DUPLICATE KEY UPDATE）：事务包裹 Upsert 与按主键回读，行锁保护下回读期间行不被并发修改
                using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    // 失败路径由事务 Dispose 自动回滚，避免 Rollback 失败掩盖原始异常
                    var sql = BuildUpsertSql(entity, null, out var parameters);
                    affectedRows = await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

                    // 连接级取回（如 MySQL 的 LAST_INSERT_ID）在更新路径返回旧值不可用，按主键回读取当前行值
                    var parameterList = new List<DbParameter>();
                    var whereClause = BuildPrimaryKeyCondition(entity, new ParameterNameAllocator(), out var pkParameter);
                    parameterList.Add(pkParameter);

                    var selectIdentitySql = sqlBuilder.BuildSelectSql(quotedTableName, new List<string> { quotedIdentityColumn }, whereClause);
                    var id = await dbAccess.ExecuteScalarAsync(selectIdentitySql, parameterList.ToArray(), cancellationToken).ConfigureAwait(false);
                    identityColumn.BackfillIdentity(entity, id);
                    transaction.Commit();
                }
            }

            return affectedRows;
        }
        #endregion

        #region Upsert 语句
        /// <summary>
        /// 构建 Upsert 实体的 SQL 语句（冲突键为主键），自增列取回时由数据库生成、排除出列清单；
        /// 直写路径（无自增列或自增列带显式值）传 null，自增列带显式值时进入列清单参与冲突判定。
        /// </summary>
        private string BuildUpsertSql(T entity, string quotedIdentityColumn, out DbParameter[] parameters)
        {
            // 语句内参数名统一经分配器分配（清理与防重名）
            var allocator = new ParameterNameAllocator();
            var quotedColumns = new List<string>();
            var valueSlots = new List<string>();
            var parameterList = new List<DbParameter>();

            // 除冲突键（主键）外的插入列即更新列（自增列显式值时参与插入，方言不允许更新自增列时由数据库拒绝），无更新列时显式失败
            bool hasUpdateColumn = false;

            foreach (var column in entityMetadata.Columns)
            {
                // 自增列为默认值时由数据库生成、排除出列清单，带显式值时进列清单
                if (column.IsIdentity && column.IsDefaultValue(entity))
                    continue;

                if (!column.IsPrimaryKey && !column.IsIdentity)
                    hasUpdateColumn = true;

                var dbParameter = column.CreateParameterForEntity(parameterBuilder, allocator, entity);
                quotedColumns.Add(sqlDialect.QuoteIdentifier(column.ColumnName));
                valueSlots.Add(dbParameter.ParameterName);
                parameterList.Add(dbParameter);
            }

            if (!hasUpdateColumn)
                throw new NotSupportedException($"实体表 '{entityMetadata.TableName}' 除主键与自增列外没有可更新的列，无法构建 Upsert 语句。");

            parameters = parameterList.ToArray();
            var conflictKey = sqlDialect.QuoteIdentifier(entityMetadata.PrimaryKey.ColumnName);// 冲突键 = 主键
            return sqlBuilder.InsertUpsert.BuildUpsertSql(quotedTableName, quotedColumns, valueSlots, conflictKey, quotedIdentityColumn);
        }
        #endregion
    }
}
