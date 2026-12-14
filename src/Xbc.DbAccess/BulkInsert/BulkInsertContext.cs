using System.Data;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 批量插入操作的上下文。
    /// </summary>
    public sealed class BulkInsertContext
    {
        /// <summary>
        /// 架构名。
        /// </summary>
        public string Schema { get; }

        /// <summary>
        /// 表名。
        /// </summary>
        public string TableName { get; }

        /// <summary>
        /// 目标列集。
        /// </summary>
        public IReadOnlyList<BulkInsertColumn> Columns { get; }

        /// <summary>
        /// 行数据，每个数组为一行数据，数组元素与 <see cref="Columns"/> 一一对应。
        /// </summary>
        public IEnumerable<object[]> Rows { get; }

        /// <summary>
        /// 初始化批量插入操作的上下文。
        /// </summary>
        /// <param name="schema">架构名。</param>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">目标列集。</param>
        /// <param name="rows">行数据。</param>
        public BulkInsertContext(string schema, string tableName, IReadOnlyList<BulkInsertColumn> columns, IEnumerable<object[]> rows)
        {
            Guard.ThrowIfNullOrWhiteSpace(tableName, nameof(tableName));
            Guard.ThrowIfNullOrEmpty(columns, nameof(columns));
            Guard.ThrowIfNull(rows, nameof(rows));

            Schema = schema;
            TableName = tableName;
            Columns = columns;
            Rows = rows;
        }

        /// <summary>
        /// 将列集与行数据构建为 <see cref="DataTable"/>，供以 DataTable 为数据源的原生 bulk API 使用。调用本方法时才真正枚举行数据。
        /// </summary>
        public DataTable BuildDataTable()
        {
            var table = new DataTable();
            foreach (var column in Columns)
            {
                table.Columns.Add(column.ColumnName, column.ClrType);
            }

            int rowIndex = 0;
            foreach (var row in Rows)
            {
                // 校验行数据的长度是否与列数一致，必须一一对应
                if (row.Length != table.Columns.Count)
                    throw new InvalidOperationException($"批量插入的第 {rowIndex} 行数据包含 {row.Length} 个值，与目标列数 {Columns.Count} 不一致。");

                table.Rows.Add(row);
                rowIndex++;
            }

            return table;
        }
    }
}
