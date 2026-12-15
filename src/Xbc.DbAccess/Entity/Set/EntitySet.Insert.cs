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

            // 1:1 引用键列同步
            SyncOneToOneForeignKeys(entity);

            // 令牌列为默认值时生成初始令牌（幂等）
            EnsureConcurrencyToken(entity);

            int affectedRows;
            var identityColumn = entityMetadata.IdentityColumn;

            // 无自增列或自增列带显式值：全部映射列按值写入，单语句直接执行（SQL Server 上显式值需调用方自行开启 IDENTITY_INSERT）
            if (identityColumn == null || !identityColumn.IsDefaultValue(entity))
            {
                var sql = BuildInsertSql(entity, out var parameters);
                affectedRows = await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // 自增列为默认值：由数据库生成并回填，探测取回方式并按需开连接作用域
                affectedRows = await InsertWithIdentityAsync(entity, cancellationToken).ConfigureAwait(false);
            }

            // 插入完成后同步 1:N 集合导航键列
            SyncOneToManyForeignKeys(entity);
            return affectedRows;
        }

        /// <summary>
        /// 插入自增列为默认值的实体并回填自增 ID，探测方言取回方式后构建语句模板（占位参数骨架）并重绑执行。
        /// <para>SELECT IDENTITY 方言的两条语句由本方法开连接作用域保证同连接执行，其余取回方式为单语句、无需作用域。</para>
        /// </summary>
        private async Task<int> InsertWithIdentityAsync(T entity, CancellationToken cancellationToken)
        {
            var serverInfo = await dbAccess.Factory.GetServerInfoAsync().ConfigureAwait(false);
            var mode = sqlDialect.InsertIdentity.GetInsertIdentityMode(serverInfo);

            // SELECT IDENTITY 取回方式需先 INSERT 再执行取回语句，两条语句同连接执行，由本方法开连接作用域保证；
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
        /// 按模板执行 INSERT 并回填自增 ID，取回方式由模板编码（输出子句读结果集、RETURNING INTO 读输出参数、SELECT IDENTITY 执行第二条取回语句）。
        /// <para>批量路径传入可复用命令租约以复用 DbCommand，单条路径传 null 直接执行。</para>
        /// </summary>
        private async Task<int> ExecuteIdentityInsertAsync(T entity, IdentityInsertTemplate template, ReusableCommand insertCommand, CancellationToken cancellationToken)
        {
            // 重绑输入参数值（参数数组末尾的输出参数由驱动写回，不在重绑范围）
            for (int i = 0; i < template.InsertColumns.Count; i++)
            {
                RebindValue(template.Parameters[i], template.InsertColumns[i], entity);
            }

            switch (template.Mode)
            {
                case InsertIdentityMode.OutputClause:
                    {
                        // 输出子句：从结果集第一行第一列取回 ID
                        object id = await ExecuteScalarAsync(template.Sql, template.Parameters, insertCommand, cancellationToken).ConfigureAwait(false);
                        entityMetadata.IdentityColumn.BackfillIdentity(entity, id);
                        return 1;
                    }
                case InsertIdentityMode.ReturningInto:
                    {
                        // RETURNING INTO：输出参数值随语句执行写回模板参数对象，执行后读取
                        var affectedRows = await ExecuteNonQueryAsync(template.Sql, template.Parameters, insertCommand, cancellationToken).ConfigureAwait(false);
                        if (affectedRows <= 0)
                            return affectedRows;

                        entityMetadata.IdentityColumn.BackfillIdentity(entity, template.IdentityOutputParameter.Value);
                        return affectedRows;
                    }
                case InsertIdentityMode.SelectLastInsertId:
                    {
                        // SELECT IDENTITY：先 INSERT，随后执行取回语句，两条语句同一连接由调用方保证（单条路径开连接作用域，批量路径经命令租约复用连接）
                        var affectedRows = await ExecuteNonQueryAsync(template.Sql, template.Parameters, insertCommand, cancellationToken).ConfigureAwait(false);
                        if (affectedRows <= 0)
                            return affectedRows;

                        var id = await ExecuteScalarAsync(template.GetIdSql, null, insertCommand, cancellationToken).ConfigureAwait(false);
                        entityMetadata.IdentityColumn.BackfillIdentity(entity, id);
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
            if (entityMetadata.IdentityColumn != null)
                return await InsertRangeWithIdentityAsync(entityList, cancellationToken).ConfigureAwait(false);

            // 无自增列且方言启用逐条策略（如 SQLite）：逐条插入并复用参数
            if (sqlDialect.PreferRowByRowBatchInsert)
                return await InsertRangeRowByRowAsync(entityList, cancellationToken).ConfigureAwait(false);

            // 无自增列：多值批量插入，事务决策内聚在路径内
            return await InsertRangeMultiValueAsync(entityList, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 逐条插入带自增列的实体列表，自增列为默认值时由数据库生成并回填，带显式值时按值写入，外层事务保证原子性。
        /// <para>取回方式在方法开头探测（结果有缓存）；取回路径语句模板与显式值路径语句骨架均惰性构建一次、行间重绑参数值，经命令租约复用 DbCommand，SELECT IDENTITY 方言的同连接要求由外层事务覆盖。</para>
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
                    SyncOneToOneForeignKeys(entity);
                    EnsureConcurrencyToken(entity);

                    if (entityMetadata.IdentityColumn.IsDefaultValue(entity))
                    {
                        // 默认值：由数据库生成并回填，模板首遇构建一次
                        template ??= BuildIdentityInsertTemplate(mode);
                        totalAffectedRows += await ExecuteIdentityInsertAsync(entity, template, insertCommand, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        // 显式值：按值写入，无需回填，语句与参数骨架首遇构建一次，行间重绑参数值
                        if (explicitSql == null)
                            explicitSql = BuildInsertSql(entity, out explicitParameters);

                        // 列序与参数序一一对应，方言归一化随重绑执行
                        for (int i = 0; i < entityMetadata.Columns.Count; i++)
                        {
                            RebindValue(explicitParameters[i], entityMetadata.Columns[i], entity);
                        }

                        totalAffectedRows += await ExecuteNonQueryAsync(explicitSql, explicitParameters, insertCommand, cancellationToken).ConfigureAwait(false);
                    }

                    SyncOneToManyForeignKeys(entity);
                }

                transaction.Commit();
                return totalAffectedRows;
            }
        }

        /// <summary>
        /// 逐条插入无自增列的实体列表（方言启用逐条策略），外层事务保证原子性。
        /// <para>INSERT 语句与参数骨架首行构建一次（列集恒定），行间仅重绑参数值，经命令租约复用 DbCommand。</para>
        /// </summary>
        private async Task<int> InsertRangeRowByRowAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            using (var insertCommand = dbAccess.CreateReusableCommand())
            {
                // 无自增列：列集恒定，SQL 与参数骨架首行构建一次，行间仅重绑参数值
                var sql = BuildInsertSql(entities[0], out var parameters);
                int totalAffectedRows = 0;

                foreach (var entity in entities)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SyncOneToOneForeignKeys(entity);
                    EnsureConcurrencyToken(entity);

                    // 列序与参数序一一对应，方言归一化随重绑执行
                    for (int i = 0; i < entityMetadata.Columns.Count; i++)
                    {
                        RebindValue(parameters[i], entityMetadata.Columns[i], entity);
                    }

                    totalAffectedRows += await ExecuteNonQueryAsync(sql, parameters, insertCommand, cancellationToken).ConfigureAwait(false);
                    SyncOneToManyForeignKeys(entity);
                }

                transaction.Commit();
                return totalAffectedRows;
            }
        }

        /// <summary>
        /// 多值批量插入，按方言单语句 VALUES 行数上限自动分批；单批为一条 INSERT 语句天然原子，多批包事务保证整体回滚。
        /// </summary>
        private async Task<int> InsertRangeMultiValueAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            // 单批可容纳时一条 INSERT 语句天然原子，无需事务；多批包事务保证原子性
            if (entities.Count <= maxRowsPerInsertBatch)
                return await InsertMultiValueBatchesAsync(entities, cancellationToken).ConfigureAwait(false);

            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                var affectedRows = await InsertMultiValueBatchesAsync(entities, cancellationToken).ConfigureAwait(false);
                transaction.Commit();
                return affectedRows;
            }
        }

        /// <summary>
        /// 执行多值分批插入，每批写入前生成初始令牌并同步 1:1 引用键列，写入后同步 1:N 集合导航键列（均纯内存同步，不自动写入对方实体）。
        /// </summary>
        private async Task<int> InsertMultiValueBatchesAsync(IReadOnlyList<T> entities, CancellationToken cancellationToken)
        {
            int maxRowsPerBatch = maxRowsPerInsertBatch;
            int totalAffectedRows = 0;

            for (int i = 0; i < entities.Count; i += maxRowsPerBatch)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var batchEntities = entities.Skip(i).Take(maxRowsPerBatch).ToList();

                // 每批写入前同步 1:1 引用键列并生成初始令牌（幂等）
                foreach (var entity in batchEntities)
                {
                    SyncOneToOneForeignKeys(entity);
                    EnsureConcurrencyToken(entity);
                }

                var sql = BuildBatchInsertSql(batchEntities, out var parameters);
                totalAffectedRows += await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);

                // 写入后同步当批 1:N 集合导航键列
                foreach (var entity in batchEntities)
                {
                    SyncOneToManyForeignKeys(entity);
                }
            }

            return totalAffectedRows;
        }
        #endregion

        #region INSERT 语句
        /// <summary>构建全部映射列按值写入的 INSERT 语句，列清单复用构造固化的全部映射列名清单。</summary>
        private string BuildInsertSql(T entity, out DbParameter[] parameters)
        {
            var allocator = new ParameterNameAllocator();
            var valueSlots = new List<string>(entityMetadata.Columns.Count);
            var parameterList = new List<DbParameter>(entityMetadata.Columns.Count);

            foreach (var column in entityMetadata.Columns)
            {
                var p = column.CreateParameterForEntity(parameterBuilder, allocator, entity);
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
                    // 带批内行索引的参数名（如 @Name_0）避免多行冲突，经分配器防重名；
                    // 满批次间 SQL 文本完全相同，利于提供程序侧的计划缓存
                    var p = column.CreateParameterForEntity(parameterBuilder, allocator.Allocate(column.ColumnName, i), entity);
                    valueSlots.Add(p.ParameterName);
                    parameterList.Add(p);
                }

                rowGroups.Add($"({string.Join(", ", valueSlots)})");
                i++;
            }

            parameters = parameterList.ToArray();

            // INSERT INTO 表名 (列名1, 列名2, ...)
            // VALUES
            //     (值1, 值2),
            //     (值1, 值2)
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
        /// 构建自增列取回路径的 INSERT 语句模板，按方言取回方式编码输出子句、输出参数与取回语句；参数为占位骨架，值由行间重绑写入。
        /// </summary>
        private IdentityInsertTemplate BuildIdentityInsertTemplate(InsertIdentityMode mode)
        {
            // 语句内参数名统一经分配器分配（清理与防重名）
            var allocator = new ParameterNameAllocator();
            var quotedColumns = new List<string>(entityMetadata.Columns.Count);
            var valueSlots = new List<string>(entityMetadata.Columns.Count);
            var parameterList = new List<DbParameter>(entityMetadata.Columns.Count);
            var insertColumns = new List<ColumnMetadata>(entityMetadata.Columns.Count);
            var quotedIdentityColumn = sqlDialect.QuoteIdentifier(entityMetadata.IdentityColumn.ColumnName);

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
                throw new NotSupportedException($"实体表 '{entityMetadata.TableName}' 没有可插入的列（全部为自增列），无法构建 INSERT 语句。");

            string sql;
            string getIdSql = null;
            DbParameter identityOutputParameter = null;

            switch (mode)
            {
                case InsertIdentityMode.OutputClause:
                    // 输出子句形态（无输出参数）：输出子句由构建器按取回列名生成，从结果集第一行第一列取回 ID
                    sql = sqlBuilder.InsertUpsert.BuildInsertSql(quotedTableName, quotedColumns, valueSlots, quotedIdentityColumn);
                    break;

                case InsertIdentityMode.ReturningInto:
                    // 自增 ID 输出参数随 INSERT 参数一并注册（末尾），参数名经分配器分配（out_ 前缀与输入列参数区分，冲突时自动让位）；
                    // RETURNING INTO 子句由参数名生成
                    identityOutputParameter = parameterBuilder.CreateParameter(
                        allocator.Allocate("out_" + entityMetadata.IdentityColumn.ColumnName),
                        DBNull.Value,
                        entityMetadata.IdentityColumn.DbType,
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
        /// 自增列取回路径的 INSERT 语句模板：取回方式、SQL 文本与参数骨架（占位参数）在构建时编码，SQL 文本与参数骨架跨行恒定，
        /// 行间仅重绑输入参数值（方言值归一化随重绑执行）。
        /// </summary>
        private sealed class IdentityInsertTemplate
        {
            /// <summary>取回方式（构建时由方言探测结果编码），执行时按此分支。</summary>
            public InsertIdentityMode Mode { get; }

            /// <summary>INSERT 语句（输出子句/RETURNING INTO 形态），SelectLastInsertId 形态为纯 INSERT。</summary>
            public string Sql { get; }

            /// <summary>SELECT IDENTITY 取回语句（该形态才有），其余形态为 null。</summary>
            public string GetIdSql { get; }

            /// <summary>进入 INSERT 列清单的列（全部映射列减自增列），与参数数组一一对应，供行间重绑列值。</summary>
            public IReadOnlyList<ColumnMetadata> InsertColumns { get; }

            /// <summary>占位参数数组（输入参数，RETURNING INTO 形态时末尾附输出参数），行间重绑输入参数值。</summary>
            public DbParameter[] Parameters { get; }

            /// <summary>自增 ID 输出参数（RETURNING INTO 形态才有），执行后读回；其余形态为 null。</summary>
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
