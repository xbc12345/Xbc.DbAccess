using System.Data;
using System.Data.Common;
using System.Text;

namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// 实体插入操作（单条/批量）、自增 ID 取回与 INSERT 语句构建。
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        #region 单条插入
        /// <inheritdoc/>
        public async Task<int> InsertAsync(T entity, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(entity, nameof(entity));

            // 写入前同步 1:1 键列
            SyncOneToOneKeys(entity);

            // 令牌列为默认值时生成初始令牌（幂等）
            EnsureConcurrencyToken(entity);

            int affectedRows;
            var identityColumn = entityMetadata.Identity;

            // 无自增列或自增列带显式值：全部映射列按值写入，单语句直接执行（SQL Server 上显式值需调用方自行开启 IDENTITY_INSERT）
            if (identityColumn == null || !identityColumn.IsDefaultValue(entity))
            {
                var sql = BuildInsertSql(out var parameters);

                // 列序与参数序一一对应，方言归一化随重绑执行
                for (int i = 0; i < entityMetadata.Columns.Count; i++)
                {
                    RebindValue(parameters[i], entityMetadata.Columns[i], entity);
                }

                affectedRows = await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // 自增列为默认值：由数据库生成并回填，探测取回方式并按需开连接作用域
                affectedRows = await InsertWithIdentityAsync(entity, cancellationToken).ConfigureAwait(false);
            }

            // 写入完成后同步 1:N 键列
            SyncOneToManyKeys(entity);
            return affectedRows;
        }

        /// <summary>
        /// 插入自增列为默认值的实体并回填自增 ID，探测方言取回方式后构建语句模板（占位参数骨架）并重绑执行。
        /// <para>SelectLastInsertId 方式的两条语句由本方法开连接作用域保证同连接执行，其余取回方式为单语句、无需作用域。</para>
        /// </summary>
        private async Task<int> InsertWithIdentityAsync(T entity, CancellationToken cancellationToken)
        {
            var serverInfo = await dbAccess.Factory.GetServerInfoAsync().ConfigureAwait(false);
            var mode = sqlDialect.InsertIdentity.GetInsertIdentityMode(serverInfo);

            // SelectLastInsertId 取回方式需先 INSERT 再执行取回语句，两条语句需在同个连接上执行；
            // OUTPUT/RETURNING 结果集或 RETURNING INTO 输出参数均为单语句取回，无需作用域
            using (var scope = mode == InsertIdentityMode.SelectLastInsertId
                ? await dbAccess.BeginConnectionScopeAsync(cancellationToken).ConfigureAwait(false)
                : null)
            {
                // 单条路径模板仅本次执行使用，无复用意义
                var template = BuildIdentityInsertTemplate(mode);
                return await ExecuteIdentityInsertAsync(entity, template, insertCommand: null, cancellationToken).ConfigureAwait(false);
            }
        }
        #endregion

        #region 自增列处理
        /// <summary>
        /// 按模板执行 INSERT 并回填自增 ID，取回方式由模板决定。
        /// </summary>
        private async Task<int> ExecuteIdentityInsertAsync(T entity, IdentityInsertTemplate template, ReusableCommand insertCommand, CancellationToken cancellationToken)
        {
            // 重绑输入参数值（参数数组末尾的输出参数由驱动写回，不在重绑范围）
            for (int i = 0; i < template.InsertColumns.Count; i++)
            {
                template.Parameters[i].Value = parameterBuilder.NormalizeDbValue(template.InsertColumns[i].GetValueForDb(entity));
            }

            switch (template.Mode)
            {
                case InsertIdentityMode.OutputClause:
                    {
                        // 输出子句：从结果集第一行第一列取回 ID
                        object id = await ExecuteScalarAsync(template.Sql, template.Parameters, insertCommand, cancellationToken).ConfigureAwait(false);
                        entityMetadata.Identity.BackfillIdentity(entity, id);
                        return 1;
                    }
                case InsertIdentityMode.ReturningInto:
                    {
                        // RETURNING INTO：输出参数值随语句执行写回模板参数对象，执行后读取
                        var affectedRows = await ExecuteNonQueryAsync(template.Sql, template.Parameters, insertCommand, cancellationToken).ConfigureAwait(false);
                        if (affectedRows <= 0)
                            return affectedRows;

                        entityMetadata.Identity.BackfillIdentity(entity, template.IdentityOutputParameter.Value);
                        return affectedRows;
                    }
                case InsertIdentityMode.SelectLastInsertId:
                    {
                        // SelectLastInsertId：先 INSERT，随后执行取回语句，两条语句同一连接由调用方保证（单条路径开连接作用域，批量路径经命令租约复用连接）
                        var affectedRows = await ExecuteNonQueryAsync(template.Sql, template.Parameters, insertCommand, cancellationToken).ConfigureAwait(false);
                        if (affectedRows <= 0)
                            return affectedRows;

                        var id = await ExecuteScalarAsync(template.GetIdSql, null, insertCommand, cancellationToken).ConfigureAwait(false);
                        entityMetadata.Identity.BackfillIdentity(entity, id);
                        return affectedRows;
                    }
                default:
                    throw new NotSupportedException($"不支持的自增 ID 取回方式 '{template.Mode}'。");
            }
        }
        #endregion

        #region 批量插入
        /// <inheritdoc/>
        public async Task<int> InsertRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
        {
            var entityList = Guard.ToValidatedList(entities, nameof(entities));
            if (entityList.Count == 1)
                return await InsertAsync(entityList[0], cancellationToken).ConfigureAwait(false);

            // 有自增列：逐条插入，默认值由数据库生成并回填
            if (entityMetadata.Identity != null)
                return await InsertRangeWithIdentityAsync(entityList, cancellationToken).ConfigureAwait(false);

            // 无自增列且方言启用逐条策略（如 SQLite）：逐条插入并复用参数
            if (sqlDialect.PreferRowByRowBatchInsert)
                return await InsertRangeRowByRowAsync(entityList, cancellationToken).ConfigureAwait(false);

            // 无自增列：多值批量插入
            return await InsertRangeMultiValueAsync(entityList, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 逐条插入带自增列的实体列表，自增列为默认值时由数据库生成并回填，带显式值时按值写入，外层使用事务保证原子性。
        /// <para>取回路径语句模板与显式值路径语句骨架均惰性构建一次、行间重绑参数值，SelectLastInsertId 方式的同连接要求由外层事务覆盖。</para>
        /// </summary>
        private async Task<int> InsertRangeWithIdentityAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            var serverInfo = await dbAccess.Factory.GetServerInfoAsync().ConfigureAwait(false);
            var mode = sqlDialect.InsertIdentity.GetInsertIdentityMode(serverInfo);

            // 取回路径的语句模板与显式值路径的语句骨架均惰性构建一次、行间重绑参数值（两类行混合时各自复用）
            IdentityInsertTemplate template = null;
            string explicitSql = null;
            DbParameter[] explicitParameters = null;

            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            using (var insertCommand = dbAccess.CreateReusableCommand())
            {
                int totalAffectedRows = 0;
                foreach (var entity in entities)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SyncOneToOneKeys(entity);
                    EnsureConcurrencyToken(entity);

                    if (entityMetadata.Identity.IsDefaultValue(entity))
                    {
                        // 默认值：由数据库生成并回填，模板首遇构建一次
                        template ??= BuildIdentityInsertTemplate(mode);
                        totalAffectedRows += await ExecuteIdentityInsertAsync(entity, template, insertCommand, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        // 显式值：按值写入，无需回填，语句与参数骨架首遇构建一次，行间重绑参数值
                        if (explicitSql == null)
                            explicitSql = BuildInsertSql(out explicitParameters);

                        // 列序与参数序一一对应，方言归一化随重绑执行
                        for (int i = 0; i < entityMetadata.Columns.Count; i++)
                        {
                            RebindValue(explicitParameters[i], entityMetadata.Columns[i], entity);
                        }

                        totalAffectedRows += await ExecuteNonQueryAsync(explicitSql, explicitParameters, insertCommand, cancellationToken).ConfigureAwait(false);
                    }

                    SyncOneToManyKeys(entity);
                }

                transaction.Commit();
                return totalAffectedRows;
            }
        }

        /// <summary>
        /// 事务内逐条插入无自增列的实体列表（方言启用逐条策略）。
        /// </summary>
        private async Task<int> InsertRangeRowByRowAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            using (var insertCommand = dbAccess.CreateReusableCommand())
            {
                // 无自增列：列集恒定，SQL 与参数骨架首行构建一次，行间仅重绑参数值
                var sql = BuildInsertSql(out var parameters);
                int totalAffectedRows = 0;

                foreach (var entity in entities)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SyncOneToOneKeys(entity);
                    EnsureConcurrencyToken(entity);

                    // 列序与参数序一一对应，方言归一化随重绑执行
                    for (int i = 0; i < entityMetadata.Columns.Count; i++)
                    {
                        RebindValue(parameters[i], entityMetadata.Columns[i], entity);
                    }

                    totalAffectedRows += await ExecuteNonQueryAsync(sql, parameters, insertCommand, cancellationToken).ConfigureAwait(false);
                    SyncOneToManyKeys(entity);
                }

                transaction.Commit();
                return totalAffectedRows;
            }
        }

        /// <summary>
        /// 多值批量插入，按方言单语句 VALUES 行数上限自动分批；单批为一条 INSERT 语句天然原子，多批使用事务保证整体原子性。
        /// </summary>
        private async Task<int> InsertRangeMultiValueAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            // 单批可容纳时一条 INSERT 语句天然原子，无需事务
            if (entities.Count <= maxRowsPerInsertBatch)
                return await InsertMultiValueBatchesAsync(entities, cancellationToken).ConfigureAwait(false);

            // 多批写入：使用事务保证整体原子性
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                var affectedRows = await InsertMultiValueBatchesAsync(entities, cancellationToken).ConfigureAwait(false);
                transaction.Commit();
                return affectedRows;
            }
        }

        /// <summary>
        /// 执行多值分批插入。
        /// </summary>
        private async Task<int> InsertMultiValueBatchesAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            int maxRowsPerBatch = maxRowsPerInsertBatch;
            int totalAffectedRows = 0;

            for (int i = 0; i < entities.Count; i += maxRowsPerBatch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batchEntities = entities.Skip(i).Take(maxRowsPerBatch).ToList();

                // 每批写入前同步 1:1 键列并生成初始令牌（幂等）
                foreach (var entity in batchEntities)
                {
                    SyncOneToOneKeys(entity);
                    EnsureConcurrencyToken(entity);
                }

                var sql = BuildBatchInsertSql(batchEntities, out var parameters);
                totalAffectedRows += await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

                // 写入完成后同步当批 1:N 键列
                foreach (var entity in batchEntities)
                {
                    SyncOneToManyKeys(entity);
                }
            }

            return totalAffectedRows;
        }
        #endregion

        #region INSERT 语句
        /// <summary>
        /// 构建全部映射列按值写入的 INSERT 语句骨架，列清单复用构造固化的全部映射列名清单；参数为占位骨架，值由执行前重绑写入。
        /// </summary>
        private string BuildInsertSql(out DbParameter[] parameters)
        {
            var allocator = new ParameterNameAllocator();
            var valueSlots = new List<string>(entityMetadata.Columns.Count);
            var parameterList = new List<DbParameter>(entityMetadata.Columns.Count);

            foreach (var column in entityMetadata.Columns)
            {
                var p = column.CreateParameterForDbValue(parameterBuilder, allocator, DBNull.Value);
                valueSlots.Add(p.ParameterName);
                parameterList.Add(p);
            }

            parameters = parameterList.ToArray();
            return sqlBuilder.InsertUpsert.BuildInsertSql(quotedTableName, quotedColumnNames, valueSlots);
        }

        /// <summary>
        /// 构建无自增列实体的批量 INSERT 语句（多值插入），列清单复用构造固化的全部映射列名清单（各批与多次调用复用）。
        /// </summary>
        private string BuildBatchInsertSql(IEnumerable<T> entities, out DbParameter[] parameters)
        {
            var allocator = new ParameterNameAllocator();
            var parameterList = new List<DbParameter>();
            var rowGroups = new List<string>();
            int i = 0;

            foreach (var entity in entities)
            {
                var valueSlots = new List<string>(quotedColumnNames.Count);
                foreach (var column in entityMetadata.Columns)
                {
                    var p = column.CreateParameterForEntity(parameterBuilder, allocator.Allocate(column.ColumnName, i), entity);
                    valueSlots.Add(p.ParameterName);
                    parameterList.Add(p);
                }

                rowGroups.Add($"({string.Join(", ", valueSlots)})");
                i++;
            }

            parameters = parameterList.ToArray();

            // INSERT INTO 表名 (列1, 列2, ...)
            // VALUES
            //     (@列1_0, @列2_0),
            //     (@列1_1, @列2_1)
            // ...
            var sb = new StringBuilder();
            sb.AppendLine($"INSERT INTO {quotedTableName}");
            sb.AppendLine($"    ({string.Join(", ", quotedColumnNames)})");
            sb.AppendLine("VALUES");
            sb.AppendLine($"    {string.Join($",{Environment.NewLine}    ", rowGroups)}");
            return sb.ToString();
        }
        #endregion

        #region 自增取回模板
        /// <summary>
        /// 构建自增列取回路径的 INSERT 语句模板，按方言取回方式决定输出子句、输出参数与取回语句；参数为占位骨架，值由行间重绑写入。
        /// </summary>
        private IdentityInsertTemplate BuildIdentityInsertTemplate(InsertIdentityMode mode)
        {
            var allocator = new ParameterNameAllocator();
            var quotedColumns = new List<string>(entityMetadata.Columns.Count);
            var valueSlots = new List<string>(entityMetadata.Columns.Count);
            var parameterList = new List<DbParameter>(entityMetadata.Columns.Count);
            var insertColumns = new List<ColumnMetadata>(entityMetadata.Columns.Count);
            var quotedIdentityColumn = sqlDialect.QuoteIdentifier(entityMetadata.Identity.ColumnName);

            foreach (var column in entityMetadata.Columns)
            {
                // 自增列由数据库生成，不进列清单
                if (column.IsIdentity)
                    continue;

                // 占位参数，值由行间重绑写入
                var p = column.CreateParameterForDbValue(parameterBuilder, allocator, DBNull.Value);
                quotedColumns.Add(sqlDialect.QuoteIdentifier(column.ColumnName));
                valueSlots.Add(p.ParameterName);
                parameterList.Add(p);
                insertColumns.Add(column);
            }

            // 全部为自增列的退化场景无法生成合法的 INSERT 语句，显式失败
            if (quotedColumns.Count == 0)
                throw new NotSupportedException($"实体表 '{entityMetadata.TableName}' 没有可插入的列，无法构建 INSERT 语句。");

            string sql;
            string getIdSql = null;// SelectLastInsertId 取回方式的查询语句
            DbParameter identityOutputParameter = null;

            switch (mode)
            {
                case InsertIdentityMode.OutputClause:
                    // 输出子句形态（无输出参数）：输出子句由构建器按取回列名生成，从结果集第一行第一列取回 ID
                    sql = sqlBuilder.InsertUpsert.BuildInsertSql(quotedTableName, quotedColumns, valueSlots, quotedIdentityColumn);
                    break;

                case InsertIdentityMode.ReturningInto:
                    // 自增 ID 输出参数随 INSERT 参数一并注册（末尾），参数名经分配器分配（_Out 后缀与输入列参数区分，冲突时自动让位）；
                    identityOutputParameter = parameterBuilder.CreateParameter(
                        allocator.Allocate(entityMetadata.Identity.ColumnName + "_Out"),
                        DBNull.Value,
                        entityMetadata.Identity.DbType,
                        ParameterDirection.Output);
                    parameterList.Add(identityOutputParameter);
                    sql = sqlBuilder.InsertUpsert.BuildInsertSql(quotedTableName, quotedColumns, valueSlots, quotedIdentityColumn, identityOutputParameter.ParameterName);
                    break;

                default:
                    // 取回语句先生成，不支持的方言在此即抛异常，避免 INSERT 已成功、取 ID 失败的挫败路径
                    sql = sqlBuilder.InsertUpsert.BuildInsertSql(quotedTableName, quotedColumns, valueSlots);
                    getIdSql = sqlDialect.InsertIdentity.SelectLastInsertId(quotedIdentityColumn);
                    break;
            }

            return new IdentityInsertTemplate(mode, sql, getIdSql, insertColumns, parameterList.ToArray(), identityOutputParameter);
        }

        /// <summary>
        /// 自增列取回路径的 INSERT 语句模板，构建时固化取回方式、SQL 文本与占位参数骨架，行间重绑参数值。
        /// </summary>
        private sealed class IdentityInsertTemplate
        {
            /// <summary>
            /// 取回方式。
            /// </summary>
            public InsertIdentityMode Mode { get; }

            /// <summary>
            /// INSERT 语句。
            /// </summary>
            public string Sql { get; }

            /// <summary>
            /// SelectLastInsertId 取回语句（该形态才有），其余形态为 null。
            /// </summary>
            public string GetIdSql { get; }

            /// <summary>
            /// 进入 INSERT 列清单的列（全部映射列减自增列），与参数数组按位对应。
            /// </summary>
            public IReadOnlyList<ColumnMetadata> InsertColumns { get; }

            /// <summary>
            /// 占位参数数组（输入参数，ReturningInto 形态时末尾附输出参数），行间重绑输入参数值。
            /// </summary>
            public DbParameter[] Parameters { get; }

            /// <summary>
            /// 自增 ID 输出参数（ReturningInto 形态才有），执行后读回；其余形态为 null。
            /// </summary>
            public DbParameter IdentityOutputParameter { get; }

            public IdentityInsertTemplate(
                InsertIdentityMode mode,
                string sql,
                string getIdSql,
                IReadOnlyList<ColumnMetadata> insertColumns,
                DbParameter[] parameters,
                DbParameter identityOutputParameter)
            {
                Mode = mode;
                Sql = sql;
                GetIdSql = getIdSql;
                InsertColumns = insertColumns;
                Parameters = parameters;
                IdentityOutputParameter = identityOutputParameter;
            }
        }
        #endregion
    }
}
