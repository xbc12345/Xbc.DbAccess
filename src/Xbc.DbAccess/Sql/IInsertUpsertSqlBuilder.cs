namespace Xbc.DbAccess
{
    /// <summary>
    /// INSERT/Upsert 语句组装契约：语句组装域的写入侧（区别于方言的片段生成域）。
    /// <para>自增取回子句（OUTPUT/RETURNING/RETURNING INTO）随语句组装生成；自增列带显式值时按值写入（需要显式插入自增列的方言由调用方自行开启，如 SQL Server 的 SET IDENTITY_INSERT），取回方式的探测归方言域的 <see cref="IInsertIdentityDialect"/>。</para>
    /// </summary>
    public interface IInsertUpsertSqlBuilder
    {
        /// <summary>
        /// 构建插入语句。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">列名列表。</param>
        /// <param name="values">值占位符列表（与列名列表平行）。</param>
        /// <param name="identityColumn">自增列名，null 表示无自增列参与取回。</param>
        /// <param name="identityParameterName">自增 ID 输出参数名（含前缀）。</param>
        string BuildInsertSql(string tableName, List<string> columns, List<string> values, string identityColumn = null, string identityParameterName = null);

        /// <summary>
        /// 构建 Upsert 语句（存在则更新，不存在则插入）。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">列名列表（含主键；自增列默认值时排除，显式值时包含）。</param>
        /// <param name="values">值占位符列表（与列名列表平行）。</param>
        /// <param name="conflictKey">冲突键列名（主键列名）。</param>
        /// <param name="identityColumn">自增列名，null 表示无自增列参与取回。</param>
        string BuildUpsertSql(string tableName, List<string> columns, List<string> values, string conflictKey, string identityColumn = null);
    }
}
