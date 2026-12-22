using MySqlConnector;
using System.Data.Common;

namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 原生批量插入器。
    /// <para>基于 <see cref="MySqlBulkCopy"/>，<see cref="BulkInsertOptions"/> 的 BatchSize 被静默忽略、CommandTimeout 映射为 BulkCopyTimeout，行数据全量物化到内存。</para>
    /// </summary>
    public sealed class MySqlBulkInserter : IDbBulkInserter
    {
        /// <summary>
        /// MySQL 原生批量插入器实例。
        /// </summary>
        public static readonly MySqlBulkInserter Instance = new MySqlBulkInserter();

        private MySqlBulkInserter()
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

            var mySqlConnection = connection as MySqlConnection;
            if (mySqlConnection == null)
                throw new ArgumentException($"批量插入需要 MySQL 连接，实际类型为 '{connection.GetType()}'。", nameof(connection));

            var mySqlTransaction = transaction as MySqlTransaction;
            if (transaction != null && mySqlTransaction == null)
                throw new ArgumentException($"批量插入需要 MySQL 事务，实际类型为 '{transaction.GetType()}'。", nameof(transaction));

            var bulkCopy = new MySqlBulkCopy(mySqlConnection, mySqlTransaction);
            if (options != null && options.CommandTimeout != null)
                bulkCopy.BulkCopyTimeout = options.CommandTimeout.Value;

            context = context.WithRowLengthValidation();
            bulkCopy.DestinationTableName = MySqlDialect.Instance.QuoteTableName(context.Schema, context.TableName);

            for (int i = 0; i < context.Columns.Count; i++)
            {
                bulkCopy.ColumnMappings.Add(new MySqlBulkCopyColumnMapping(i, context.Columns[i].ColumnName));
            }

            var dataTable = context.BuildDataTable();
            var result = await bulkCopy.WriteToServerAsync(dataTable, cancellationToken).ConfigureAwait(false);
            return result.RowsInserted;
        }
    }
}
