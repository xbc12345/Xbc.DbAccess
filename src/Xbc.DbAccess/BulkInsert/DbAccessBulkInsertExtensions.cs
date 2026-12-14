using System.Data.Common;
using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供批量插入扩展方法，不经实体层，直接按 <see cref="BulkInsertContext"/> 描述的目标表、列集与行数据批量写入。
    /// </summary>
    public static class DbAccessBulkInsertExtensions
    {
        /// <summary>
        /// 行缓冲区容量上限，避免异常巨大的批次一次性分配过量内存。
        /// </summary>
        private const int MaxBatchRowsBufferCapacity = 4096;

        /// <summary>
        /// 批量插入数据，返回受影响的行数。
        /// <para>提供程序有原生批量 API 时走原生路径，否则回退批量 INSERT。</para>
        /// </summary>
        public static Task<long> BulkInsertAsync(
            this IDbAccess dbAccess,
            BulkInsertContext context,
            BulkInsertOptions options = null,
            CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNull(context, nameof(context));
            ValidateBulkInsertOptions(options);

            // 创建上下文，延迟到遍历数据行时才校验数据行与目标列的长度是否一致
            context = new BulkInsertContext(
                context.Schema,
                context.TableName,
                context.Columns,
                WithRowLengthValidation(context.Rows, context.Columns.Count));

            var inserter = dbAccess.ProviderFactory.BulkInserter;
            if (inserter != null)
                return InsertRangeWithInserterAsync(dbAccess, inserter, context, options, cancellationToken);

            // 回退路径下方言启用逐条策略（如 SQLite）时逐条执行，否则使用多值 INSERT
            if (dbAccess.ProviderFactory.SqlDialect.PreferRowByRowBatchInsert)
                return InsertRangeRowByRowAsync(dbAccess, context, cancellationToken);

            return InsertRangeMultiValueAsync(dbAccess, context, cancellationToken);
        }

        /// <summary>
        /// 校验批量插入选项值的合法性。
        /// </summary>
        /// <param name="options">批量插入选项，null 时跳过校验。</param>
        private static void ValidateBulkInsertOptions(BulkInsertOptions options)
        {
            if (options == null)
                return;

            if (options.BatchSize != null && options.BatchSize.Value <= 0)
                throw new ArgumentException("参数 options.BatchSize 不能为零或负数。", nameof(options));

            if (options.CommandTimeout != null && options.CommandTimeout.Value < 0)
                throw new ArgumentException("参数 options.CommandTimeout 不能为负数。", nameof(options));
        }

        /// <summary>
        /// 以惰性枚举逐行校验行数组长度与目标列数是否一致，异常消息携带行号（延迟枚举不破坏流式写入）。
        /// </summary>
        private static IEnumerable<object[]> WithRowLengthValidation(IEnumerable<object[]> rows, int columnCount)
        {
            int rowIndex = 0;
            foreach (var row in rows)
            {
                if (row.Length != columnCount)
                    throw new InvalidOperationException($"批量插入的第 {rowIndex} 行数据包含 {row.Length} 个值，与目标列数 {columnCount} 不一致。");

                rowIndex++;
                yield return row;
            }
        }

        /// <summary>
        /// 使用原生批量插入器批量写数据，返回受影响的行数。
        /// </summary>
        private static async Task<long> InsertRangeWithInserterAsync(
            IDbAccess dbAccess,
            IDbBulkInserter inserter,
            BulkInsertContext context,
            BulkInsertOptions options,
            CancellationToken cancellationToken)
        {
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                // 原生 API 需要提供程序的连接与事务（框架事务为包装器），从包装器取内部实例
                var transactionWrapper = transaction as NestedDbTransaction;
                if (transactionWrapper == null)
                    throw new NotSupportedException($"批量插入操作需要 '{typeof(NestedDbTransaction)}' 类型的事务包装器以获取提供程序的原生连接与事务，实际类型为 '{transaction.GetType()}'。");

                var innerConnection = transactionWrapper.InnerConnection;
                if (innerConnection is DbConnectionWrapper connectionWrapper)
                    innerConnection = connectionWrapper.UnderlyingConnection;

                var affectedRows = await inserter.InsertAsync(innerConnection, transactionWrapper.InnerTransaction, context, options, cancellationToken).ConfigureAwait(false);
                transaction.Commit();
                return affectedRows;
            }
        }

        /// <summary>
        /// 逐行插入数据，返回受影响的行数。
        /// <para>在事务内逐行执行 INSERT 语句，SQL 和参数对象只构建一次，行间仅重绑参数值，DbCommand 对象经 ReusableCommand 进行复用。</para>
        /// </summary>
        private static async Task<long> InsertRangeRowByRowAsync(IDbAccess dbAccess, BulkInsertContext context, CancellationToken cancellationToken)
        {
            var sqlDialect = dbAccess.ProviderFactory.SqlDialect;
            var parameterBuilder = dbAccess.ProviderFactory.ParameterBuilder;
            var allocator = new ParameterNameAllocator();
            var quotedColumns = new List<string>(context.Columns.Count);
            var valueSlots = new List<string>(context.Columns.Count);
            var parameters = new DbParameter[context.Columns.Count];

            for (int i = 0; i < context.Columns.Count; i++)
            {
                var p = parameterBuilder.CreateParameter(allocator.Allocate(context.Columns[i].ColumnName), null);
                quotedColumns.Add(sqlDialect.QuoteIdentifier(context.Columns[i].ColumnName));
                valueSlots.Add(p.ParameterName);
                parameters[i] = p;
            }

            var sql = new StringBuilder()
                .AppendLine($"INSERT INTO {sqlDialect.QuoteTableName(context.Schema, context.TableName)}")
                .AppendLine($"    ({string.Join(", ", quotedColumns)})")
                .AppendLine("VALUES")
                .AppendLine($"    ({string.Join(", ", valueSlots)})")
                .ToString();

            long totalAffectedRows = 0;
            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            using (var insertCommand = dbAccess.CreateReusableCommand())
            {
                foreach (var row in context.Rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // 行值即要插入的值，值为 null 时转换为 DBNull.Value
                    for (int c = 0; c < row.Length; c++)
                    {
                        parameters[c].Value = row[c] ?? DBNull.Value;
                    }

                    totalAffectedRows += insertCommand != null
                        ? await insertCommand.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false)
                        : await dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
                }

                transaction.Commit();
            }

            return totalAffectedRows;
        }

        /// <summary>
        /// 使用多值 INSERT 语句批量插入数据，返回受影响的行数。
        /// <para>在事务内按方言参数数量与单语句 VALUES 行数上限自动分批执行。</para>
        /// </summary>
        private static async Task<long> InsertRangeMultiValueAsync(IDbAccess dbAccess, BulkInsertContext context, CancellationToken cancellationToken)
        {
            var sqlDialect = dbAccess.ProviderFactory.SqlDialect;
            var quotedColumns = new List<string>(context.Columns.Count);

            foreach (var column in context.Columns)
            {
                quotedColumns.Add(sqlDialect.QuoteIdentifier(column.ColumnName));
            }

            var maxRowsPerBatch = sqlDialect.GetMaxRowsPerInsertBatch(context.Columns.Count);
            long totalAffectedRows = 0;

            using (var transaction = await dbAccess.BeginTransactionAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                // 缓冲区容量设上限，避免异常巨大的批次一次性分配过量内存，同时又避免分配过少内存时的效率问题
                // 例如 maxRowsPerBatch 为 40000 时，预先只分配 4096 行内存，避免实际数据只有 5000 行时分配了 40000 行内存
                var batchRows = new List<object[]>(Math.Min(maxRowsPerBatch, MaxBatchRowsBufferCapacity));
                foreach (var row in context.Rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    batchRows.Add(row);

                    if (batchRows.Count < maxRowsPerBatch)
                        continue;

                    totalAffectedRows += await ExecuteMultiValueBatchAsync(dbAccess, context, quotedColumns, batchRows, cancellationToken).ConfigureAwait(false);
                    batchRows.Clear();
                }

                // 尾批可能不足每批最大行数，循环结束后单独补执行
                if (batchRows.Count > 0)
                    totalAffectedRows += await ExecuteMultiValueBatchAsync(dbAccess, context, quotedColumns, batchRows, cancellationToken).ConfigureAwait(false);

                transaction.Commit();
            }

            return totalAffectedRows;
        }

        /// <summary>
        /// 执行单个批次的多值 INSERT，返回受影响的行数。
        /// </summary>
        private static Task<int> ExecuteMultiValueBatchAsync(
            IDbAccess dbAccess,
            BulkInsertContext context,
            List<string> quotedColumns,
            List<object[]> batchRows,
            CancellationToken cancellationToken)
        {
            var sqlDialect = dbAccess.ProviderFactory.SqlDialect;
            var parameterBuilder = dbAccess.ProviderFactory.ParameterBuilder;
            var allocator = new ParameterNameAllocator();
            var parameterList = new List<DbParameter>(batchRows.Count * context.Columns.Count);
            var rowGroups = new List<string>(batchRows.Count);

            for (int i = 0; i < batchRows.Count; i++)
            {
                var row = batchRows[i];
                var valueSlots = new List<string>(context.Columns.Count);

                for (int c = 0; c < context.Columns.Count; c++)
                {
                    // 带批内行索引的参数名经分配器避让重名（如恰好存在名为 Name_0 的列时自动让位）
                    var p = parameterBuilder.CreateParameter(allocator.Allocate(context.Columns[c].ColumnName, i), row[c]);
                    valueSlots.Add(p.ParameterName);
                    parameterList.Add(p);
                }

                rowGroups.Add($"({string.Join(", ", valueSlots)})");
            }

            // INSERT INTO 表名 (列名1, 列名2, ...)
            // VALUES
            //     (值1, 值2),
            //     (值1, 值2)
            // ...
            var sb = new StringBuilder();
            sb.AppendLine($"INSERT INTO {sqlDialect.QuoteTableName(context.Schema, context.TableName)}");
            sb.AppendLine($"    ({string.Join(", ", quotedColumns)})");
            sb.AppendLine("VALUES");
            sb.AppendLine($"    {string.Join($",{Environment.NewLine}    ", rowGroups)}");
            return dbAccess.ExecuteNonQueryAsync(sb.ToString(), parameterList.ToArray(), cancellationToken);
        }
    }
}
