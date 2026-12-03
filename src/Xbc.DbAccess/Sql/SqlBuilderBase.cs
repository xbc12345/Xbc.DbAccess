using System.Text;

namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 构建器基类，提供 SELECT 语句的默认实现；INSERT/Upsert 与窗口两个组装子协议见
    /// <see cref="InsertUpsertSqlBuilderBase"/> 与 <see cref="WindowSqlBuilderBase"/>。
    /// </summary>
    internal abstract class SqlBuilderBase : ISqlBuilder
    {
        /// <inheritdoc />
        public abstract IInsertUpsertSqlBuilder InsertUpsert { get; }

        /// <inheritdoc />
        public abstract IWindowSqlBuilder Window { get; }

        /// <inheritdoc />
        public virtual string BuildSelectSql(string tableName,
            List<string> columns = null,
            string whereClause = null,
            string orderBy = null,
            bool distinct = false)
        {
            Guard.ThrowIfNullOrWhiteSpace(tableName, nameof(tableName));

            if (columns == null || columns.Count == 0)
                columns = new List<string> { "*" };

            var sqlBuilder = new StringBuilder();

            if (!distinct)
                sqlBuilder.AppendLine("SELECT");
            else
                sqlBuilder.AppendLine("SELECT DISTINCT");

            sqlBuilder.AppendLine($"    {string.Join(", ", columns)}");
            sqlBuilder.AppendLine("FROM");
            sqlBuilder.AppendLine($"    {tableName}");

            if (!string.IsNullOrEmpty(whereClause))
            {
                sqlBuilder.AppendLine("WHERE");
                sqlBuilder.AppendLine($"    {whereClause}");
            }

            if (!string.IsNullOrEmpty(orderBy))
            {
                sqlBuilder.AppendLine("ORDER BY");
                sqlBuilder.AppendLine($"    {orderBy}");
            }

            return sqlBuilder.ToString();
        }
    }
}
