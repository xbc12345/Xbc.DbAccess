namespace Xbc.DbAccess
{
    /// <summary>
    /// 批量插入操作的目标列描述。
    /// </summary>
    public sealed class BulkInsertColumn
    {
        /// <summary>
        /// 列名。
        /// </summary>
        public string ColumnName { get; }

        /// <summary>
        /// 列的 CLR 类型（可空值类型应取基础类型、枚举应取底层整数类型）。
        /// </summary>
        public Type ClrType { get; }

        /// <summary>
        /// 初始化批量插入操作的目标列描述。
        /// </summary>
        /// <param name="columnName">列名。</param>
        /// <param name="clrType">列的 CLR 类型。</param>
        public BulkInsertColumn(string columnName, Type clrType)
        {
            Guard.ThrowIfNullOrWhiteSpace(columnName, nameof(columnName));
            Guard.ThrowIfNull(clrType, nameof(clrType));

            ColumnName = columnName;
            ClrType = clrType;
        }
    }
}
