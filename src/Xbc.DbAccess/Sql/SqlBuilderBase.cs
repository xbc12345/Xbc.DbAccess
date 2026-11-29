using System.Text;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 构建器基类，提供 SELECT 语句的默认实现；INSERT/Upsert 与窗口两个组装子协议见
    /// <see cref="InsertUpsertSqlBuilderBase"/> 与 <see cref="WindowSqlBuilderBase"/>。
    /// </summary>
    internal abstract class SqlBuilderBase : ISqlBuilder
    {
        /// <summary>
        /// INSERT/Upsert 语句组装协议（组装子协议，独立无状态单例挂载，与 <see cref="ISqlDialect"/> 的子协议挂载同构）。
        /// 各构建器恒返回实例。
        /// </summary>
        public abstract IInsertUpsertSqlBuilder InsertUpsert { get; }

        /// <summary>
        /// 窗口查询语句组装协议（组装子协议，独立无状态单例挂载，与 <see cref="ISqlDialect"/> 的子协议挂载同构）。
        /// 各构建器恒返回实例。
        /// </summary>
        public abstract IWindowSqlBuilder Window { get; }

        /// <summary>
        /// 构建 SELECT 查询语句。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">列名列表，若为 null 或空列表则查询所有列。</param>
        /// <param name="whereClause">WHERE 子句。</param>
        /// <param name="orderBy">ORDER BY 子句，直接拼接进 SQL，禁止包含用户输入（防注入）。</param>
        /// <param name="distinct">是否使用 DISTINCT 关键字（标准语法，注意 <c>distinct = true</c>
        /// 时排序列必须在 <paramref name="columns"/> 投影列集内，否则 SQL Server/PostgreSQL/MySQL/Oracle
        /// 均拒绝执行——SQL 标准约束，交数据库报错，与查询层 DISTINCT 的守卫口径一致）。</param>
        /// <returns></returns>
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

            // 直接拼接进 SQL，调用方须保证不含用户输入（防注入）
            if (!string.IsNullOrEmpty(orderBy))
            {
                sqlBuilder.AppendLine("ORDER BY");
                sqlBuilder.AppendLine($"    {orderBy}");
            }

            return sqlBuilder.ToString();
        }
    }
}
