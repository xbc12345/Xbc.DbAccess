using System.Data.Common;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 原生批量插入器。
    /// <para>基于 <see cref="SqlBulkCopy"/>，<see cref="BulkInsertOptions"/> 的 BatchSize/CommandTimeout 映射为对应属性，行数据全量物化到内存；
    /// CHECK/外键约束默认不校验、触发器默认不触发，自增列显式值被静默丢弃。</para>
    /// </summary>
    public sealed class SqlServerBulkInserter : IDbBulkInserter
    {
        /// <summary>
        /// SQL Server 原生批量插入器实例。
        /// </summary>
        public static readonly SqlServerBulkInserter Instance = new SqlServerBulkInserter();

        private SqlServerBulkInserter()
        {
        }

        /// <inheritdoc />
        public async Task<long> InsertAsync(
            DbConnection connection,
            DbTransaction transaction,
            BulkInsertContext context,
            BulkInsertOptions options = null,
            CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(connection, nameof(connection));
            Guard.ThrowIfNull(context, nameof(context));

            var sqlConnection = connection as SqlConnection;
            if (sqlConnection == null)
                throw new ArgumentException($"批量插入需要 SQL Server 连接，实际类型为 '{connection.GetType()}'。", nameof(connection));

            var sqlTransaction = transaction as SqlTransaction;
            if (transaction != null && sqlTransaction == null)
                throw new ArgumentException($"批量插入需要 SQL Server 事务，实际类型为 '{transaction.GetType()}'。", nameof(transaction));

            context = context.WithRowLengthValidation();
            var dataTable = context.BuildDataTable();

            // KeepNulls：写入真正的 NULL 而非被目标列 DEFAULT 值替换（SqlBulkCopy 默认行为与 bcp 不带 -k 一致），
            // 保证与参数化插入路径（多值 INSERT）的 NULL 语义一致；注意 SqlBulkCopy 默认不校验 CHECK/FK 约束、不触发触发器
            using (var bulkCopy = new SqlBulkCopy(sqlConnection, SqlBulkCopyOptions.KeepNulls, sqlTransaction))
            {
                if (options != null)
                {
                    if (options.BatchSize != null)
                        bulkCopy.BatchSize = options.BatchSize.Value;

                    if (options.CommandTimeout != null)
                        bulkCopy.BulkCopyTimeout = options.CommandTimeout.Value;
                }

                bulkCopy.DestinationTableName = SqlServerDialect.Instance.QuoteTableName(context.Schema, context.TableName);

                foreach (var column in context.Columns)
                {
                    bulkCopy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                }

                await bulkCopy.WriteToServerAsync(dataTable, cancellationToken).ConfigureAwait(false);

#if NETFRAMEWORK
                // net462 的 System.Data.SqlClient 无 RowsCopied 属性，按写入行数计数（与数据表行数一致）
                return dataTable.Rows.Count;
#else
                return bulkCopy.RowsCopied;
#endif
            }
        }
    }
}
