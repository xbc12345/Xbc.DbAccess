namespace Xbc.DbAccess
{
    /// <summary>
    /// INSERT/Upsert 语句组装接口。
    /// </summary>
    internal interface IInsertUpsertSqlBuilder
    {
        /// <summary>
        /// 构建插入语句。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">列名列表。</param>
        /// <param name="values">值占位符列表。</param>
        /// <param name="identityColumn">自增列名，null 表示无自增列参与取回。</param>
        /// <param name="identityParameterName">自增 ID 输出参数名。</param>
        string BuildInsertSql(
            string tableName,
            List<string> columns,
            List<string> values,
            string identityColumn = null,
            string identityParameterName = null);

        /// <summary>
        /// 构建 Upsert 语句。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">列名列表。</param>
        /// <param name="values">值占位符列表。</param>
        /// <param name="conflictKey">冲突键列名（主键列名）。</param>
        /// <param name="identityColumn">自增列名，null 表示无自增列参与取回。</param>
        string BuildUpsertSql(
            string tableName,
            List<string> columns,
            List<string> values,
            string conflictKey,
            string identityColumn = null);
    }
}
