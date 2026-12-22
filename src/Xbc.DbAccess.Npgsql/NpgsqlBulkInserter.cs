using Npgsql;
using NpgsqlTypes;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Text;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 原生批量插入器。
    /// <para>基于 COPY BINARY，<see cref="BulkInsertOptions"/> 选项被静默忽略，单次流式写入全部行。</para>
    /// </summary>
    public sealed class NpgsqlBulkInserter : IDbBulkInserter
    {
        /// <summary>
        /// PostgreSQL 原生批量插入器实例。
        /// </summary>
        public static readonly NpgsqlBulkInserter Instance = new NpgsqlBulkInserter();

        // CLR 类型到 NpgsqlDbType 的映射缓存（含未映射类型的 null 负缓存）
        private static readonly ConcurrentDictionary<Type, NpgsqlDbType?> clrTypeMapCache = new ConcurrentDictionary<Type, NpgsqlDbType?>();

        private NpgsqlBulkInserter()
        {
        }

        /// <inheritdoc />
        public Task<long> InsertAsync(
            DbConnection connection,
            DbTransaction transaction,
            BulkInsertContext context,
            BulkInsertOptions options = null,
            CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(connection, nameof(connection));
            Guard.ThrowIfNull(context, nameof(context));

            var npgsqlConnection = connection as NpgsqlConnection;
            if (npgsqlConnection == null)
                throw new ArgumentException($"批量插入需要 PostgreSQL 连接，实际类型为 '{connection.GetType()}'。", nameof(connection));

            var npgsqlTransaction = transaction as NpgsqlTransaction;
            if (transaction != null && npgsqlTransaction == null)
                throw new ArgumentException($"批量插入需要 PostgreSQL 事务，实际类型为 '{transaction.GetType()}'。", nameof(transaction));

            context = context.WithRowLengthValidation();
            var copySql = BuildCopySql(context);

#if NETFRAMEWORK
            // net462 的 Npgsql 下限版本（4.1）无异步 COPY API，同步写入后返回已完成任务（取消令牌在行间检查）
            return Task.FromResult(WriteRows(npgsqlConnection, copySql, context, cancellationToken));
#else
            return InsertRowsAsync(npgsqlConnection, copySql, context, cancellationToken);
#endif
        }

#if NETFRAMEWORK
        /// <summary>
        /// 执行 COPY BINARY 写入（net462 的 Npgsql 下限版本无异步 COPY API，取消令牌在行间检查），返回已写入的行数。
        /// </summary>
        private static long WriteRows(NpgsqlConnection npgsqlConnection, string copySql, BulkInsertContext context, CancellationToken cancellationToken)
        {
            long rowCount = 0;
            using (var writer = npgsqlConnection.BeginBinaryImport(copySql))
            {
                foreach (var row in context.Rows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    writer.StartRow();

                    foreach (var value in row)
                    {
                        if (value == null || value == DBNull.Value)
                            writer.WriteNull();
                        else
                            writer.Write(value, GetWriteNpgsqlDbType(value));
                    }

                    rowCount++;
                }

                writer.Complete();
            }

            return rowCount;
        }
#else
        /// <summary>
        /// 执行 COPY BINARY 写入，返回已写入的行数。
        /// </summary>
        private static async Task<long> InsertRowsAsync(NpgsqlConnection npgsqlConnection, string copySql, BulkInsertContext context, CancellationToken cancellationToken)
        {
            long rowCount = 0;
            using (var writer = await npgsqlConnection.BeginBinaryImportAsync(copySql, cancellationToken).ConfigureAwait(false))
            {
                foreach (var row in context.Rows)
                {
                    await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);

                    foreach (var value in row)
                    {
                        if (value == null || value == DBNull.Value)
                            await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
                        else
                            await writer.WriteAsync(value, GetWriteNpgsqlDbType(value), cancellationToken).ConfigureAwait(false);
                    }

                    rowCount++;
                }

                await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
            }

            return rowCount;
        }
#endif

        /// <summary>
        /// 构建 COPY BINARY 语句，使用括号选项形式的 FORMAT BINARY，PostgreSQL 18 起不再接受旧式的无括号 BINARY 选项。
        /// </summary>
        internal static string BuildCopySql(BulkInsertContext context)
        {
            var dialect = NpgsqlDialect.Instance;
            var quotedColumns = new string[context.Columns.Count];

            for (int i = 0; i < context.Columns.Count; i++)
            {
                quotedColumns[i] = dialect.QuoteIdentifier(context.Columns[i].ColumnName);
            }

            var sb = new StringBuilder();
            sb.AppendLine("COPY " + dialect.QuoteTableName(context.Schema, context.TableName));
            sb.AppendLine($"    ({string.Join(", ", quotedColumns)})");
            sb.AppendLine("FROM STDIN (FORMAT BINARY)");
            return sb.ToString();
        }

        /// <summary>
        /// 获取 CLR 类型对应的 <see cref="NpgsqlDbType"/>（带缓存）；未映射的类型抛出异常。
        /// </summary>
        private static NpgsqlDbType GetNpgsqlDbType(Type clrType)
        {
            var npgsqlDbType = clrTypeMapCache.GetOrAdd(clrType, MapClrType);
            if (npgsqlDbType == null)
                throw new NotSupportedException($"PostgreSQL 的批量插入不支持 CLR 类型 '{clrType}'，请转换为受支持的数据库值类型。");

            return npgsqlDbType.Value;
        }

        /// <summary>
        /// 获取值写入用的 <see cref="NpgsqlDbType"/>，DateTime 按 Kind=Utc 分流写 timestamptz，其余按 CLR 类型映射；
        /// 同批混写不同 Kind 会被 Npgsql 拒绝（同一列写入类型必须一致）。
        /// </summary>
        private static NpgsqlDbType GetWriteNpgsqlDbType(object value)
        {
            if (value is DateTime dateTime && dateTime.Kind == DateTimeKind.Utc)
                return NpgsqlDbType.TimestampTz;

            return GetNpgsqlDbType(value.GetType());
        }

        /// <summary>
        /// CLR 类型到 <see cref="NpgsqlDbType"/> 的映射，未映射返回 null 作为缓存负值。
        /// </summary>
        private static NpgsqlDbType? MapClrType(Type clrType)
        {
            if (clrType == typeof(bool))
                return NpgsqlDbType.Boolean;

            if (clrType == typeof(byte) || clrType == typeof(short))
                return NpgsqlDbType.Smallint;

            if (clrType == typeof(int))
                return NpgsqlDbType.Integer;

            if (clrType == typeof(long))
                return NpgsqlDbType.Bigint;

            if (clrType == typeof(float))
                return NpgsqlDbType.Real;

            if (clrType == typeof(double))
                return NpgsqlDbType.Double;

            if (clrType == typeof(decimal))
                return NpgsqlDbType.Numeric;

            if (clrType == typeof(string))
                return NpgsqlDbType.Text;

            if (clrType == typeof(byte[]))
                return NpgsqlDbType.Bytea;

            if (clrType == typeof(DateTime))
                return NpgsqlDbType.Timestamp;

            if (clrType == typeof(DateTimeOffset))
                return NpgsqlDbType.TimestampTz;

            if (clrType == typeof(TimeSpan))
                return NpgsqlDbType.Interval;

            if (clrType == typeof(Guid))
                return NpgsqlDbType.Uuid;

            return null;
        }
    }
}
