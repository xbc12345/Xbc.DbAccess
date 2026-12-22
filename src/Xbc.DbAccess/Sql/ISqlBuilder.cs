namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 构建器接口，输入均为已引用名与参数占位符，纯拼接零方言依赖，INSERT/Upsert 与窗口组装能力经属性挂载。
    /// </summary>
    internal interface ISqlBuilder
    {
        /// <summary>
        /// INSERT/Upsert 语句组装器。
        /// </summary>
        IInsertUpsertSqlBuilder InsertUpsert { get; }

        /// <summary>
        /// 窗口查询语句组装器。
        /// </summary>
        IWindowSqlBuilder Window { get; }

        /// <summary>
        /// 构建 SELECT 查询语句，<paramref name="columns"/> 为 null 或空时查询所有列。
        /// </summary>
        string BuildSelectSql(string tableName, List<string> columns = null, string whereClause = null, string orderBy = null, bool distinct = false);
    }
}
