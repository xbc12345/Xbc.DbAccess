namespace Xbc.DbAccess
{
    /// <summary>
    /// INSERT/Upsert 语句组装契约：语句组装域的写入侧（区别于方言的片段生成域）。
    /// <para>自增取回子句（OUTPUT/RETURNING/RETURNING INTO）与 IDENTITY_INSERT 类包裹语句随语句组装生成；
    /// 取回方式的探测归方言域的 <see cref="IInsertIdentityDialect"/>。</para>
    /// </summary>
    public interface IInsertUpsertSqlBuilder
    {
        /// <summary>
        /// 构建插入语句。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">列名列表。</param>
        /// <param name="values">值列表。</param>
        /// <param name="identity">自增列参与方式，null 表示无自增列参与；默认值时由数据库生成并取回，显式值时进入列清单并生成 IDENTITY_INSERT 类包裹语句。</param>
        /// <returns></returns>
        string BuildInsertSql(string tableName, List<string> columns, List<string> values, InsertIdentityContext identity = null);

        /// <summary>
        /// 构建 Upsert 语句（存在则更新，不存在则插入）。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="insertColumns">插入列名列表（已引用，含主键；自增列默认值时排除，显式值时包含）。</param>
        /// <param name="insertValues">插入值列表（参数占位符，与 insertColumns 平行）。</param>
        /// <param name="conflictKey">冲突键列名（已引用，主键列名）。不在 insertColumns 中时，MERGE 类方言以 NULL 作为源列值以走插入路径。</param>
        /// <param name="identity">自增列参与方式，null 表示无自增列参与；取回形态仅对支持 OUTPUT/RETURNING 的方言构造，无法配合的方言（如 Oracle 的 MERGE）由调用方传 null，显式值时生成 IDENTITY_INSERT 类包裹语句。</param>
        /// <returns></returns>
        string BuildUpsertSql(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, InsertIdentityContext identity = null);
    }
}
