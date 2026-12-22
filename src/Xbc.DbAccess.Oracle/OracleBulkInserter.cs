using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 原生批量插入器。
    /// <para>基于 ODP.NET 数组绑定（ArrayBind），<see cref="BulkInsertOptions"/> 的 BatchSize 被静默忽略、CommandTimeout 映射为命令超时，单次写入全部行。</para>
    /// </summary>
    public sealed class OracleBulkInserter : IDbBulkInserter
    {
        /// <summary>
        /// Oracle 原生批量插入器实例。
        /// </summary>
        public static readonly OracleBulkInserter Instance = new OracleBulkInserter();

        private OracleBulkInserter()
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

            var oracleConnection = connection as OracleConnection;
            if (oracleConnection == null)
                throw new ArgumentException($"批量插入需要 Oracle 连接，实际类型为 '{connection.GetType()}'。", nameof(connection));

            var oracleTransaction = transaction as OracleTransaction;
            if (transaction != null && oracleTransaction == null)
                throw new ArgumentException($"批量插入需要 Oracle 事务，实际类型为 '{transaction.GetType()}'。", nameof(transaction));

            context = context.WithRowLengthValidation();
            var rows = new List<object[]>(context.Rows);
            if (rows.Count == 0)
                return 0;

            using (var command = oracleConnection.CreateCommand())
            {
                command.CommandText = BuildInsertSql(context);
                command.Transaction = oracleTransaction;
                command.ArrayBindCount = rows.Count;

                if (options != null && options.CommandTimeout != null)
                    command.CommandTimeout = options.CommandTimeout.Value;

                for (int i = 0; i < context.Columns.Count; i++)
                {
                    var columnValues = new object[rows.Count];
                    object firstValue = null;
                    for (int r = 0; r < rows.Count; r++)
                    {
                        // 经 NormalizeDbValue 归一化（bool/Guid 等类型 ODP.NET 无法直接绑定）
                        var value = OracleParameterBuilder.Instance.NormalizeDbValue(rows[r][i]);
                        columnValues[r] = value;

                        if (firstValue == null && value != null && value != DBNull.Value)
                            firstValue = value;
                    }

                    // 参数名用序号（p0、p1…），与列名解耦以规避特殊字符
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = "p" + i;

                    // 数组绑定需显式 DbType 且必须先于 Value 赋值（未指定时按首元素推断，string 等类型会抛 ArgumentException）；
                    // 推断顺序：列声明类型优先，运行时首个非空值兜底，均未映射时保持参数默认
                    parameter.DbType = GetDeclaredDbType(context.Columns[i].ClrType)
                        ?? GetRuntimeDbType(firstValue, parameter.DbType);

                    parameter.Value = columnValues;
                    command.Parameters.Add(parameter);
                }

                return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 构建数组绑定的 INSERT 语句，语句组装复用 OracleInsertUpsertSqlBuilder，占位符为 :p0、:p1…。
        /// </summary>
        internal static string BuildInsertSql(BulkInsertContext context)
        {
            var dialect = OracleDialect.Instance;
            var quotedColumns = new List<string>(context.Columns.Count);
            var valueSlots = new List<string>(context.Columns.Count);

            for (int i = 0; i < context.Columns.Count; i++)
            {
                quotedColumns.Add(dialect.QuoteIdentifier(context.Columns[i].ColumnName));
                valueSlots.Add(":p" + i);
            }

            return OracleInsertUpsertSqlBuilder.Instance.BuildInsertSql(
                dialect.QuoteTableName(context.Schema, context.TableName),
                quotedColumns,
                valueSlots);
        }

        /// <summary>
        /// 列声明类型到 DbType 的映射，bool/Guid 按归一化后的绑定类型映射，未映射返回 null。
        /// </summary>
        private static DbType? GetDeclaredDbType(Type clrType)
        {
            if (clrType == typeof(string))
                return DbType.String;

            if (clrType == typeof(decimal) || clrType == typeof(bool))
                return DbType.Decimal;

            if (clrType == typeof(int))
                return DbType.Int32;

            if (clrType == typeof(long))
                return DbType.Int64;

            if (clrType == typeof(short))
                return DbType.Int16;

            if (clrType == typeof(byte))
                return DbType.Byte;

            if (clrType == typeof(double))
                return DbType.Double;

            if (clrType == typeof(float))
                return DbType.Single;

            if (clrType == typeof(DateTime))
                return DbType.DateTime;

            if (clrType == typeof(byte[]) || clrType == typeof(Guid))
                return DbType.Binary;

            return null;
        }

        /// <summary>
        /// 首个非空绑定值的运行时类型到 DbType 的映射，未映射或无值时返回 fallback。
        /// </summary>
        private static DbType GetRuntimeDbType(object firstValue, DbType fallback)
        {
            return firstValue switch
            {
                string => DbType.String,
                decimal => DbType.Decimal,
                int => DbType.Int32,
                long => DbType.Int64,
                short => DbType.Int16,
                byte => DbType.Byte,
                double => DbType.Double,
                float => DbType.Single,
                DateTime => DbType.DateTime,
                byte[] => DbType.Binary,
                _ => fallback
            };
        }
    }
}
