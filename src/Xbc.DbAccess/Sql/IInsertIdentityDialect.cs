namespace Xbc.DbAccess
{
    /// <summary>
    /// 自增取回协议方言：INSERT 语句自增 ID 的取回方式探测与取回 SQL 生成。
    /// <para>纯 SQL 片段生成协议（方言域），不承担语句组装；组装侧契约见 <see cref="IInsertUpsertSqlBuilder"/>，
    /// 两者经 <see cref="DbAccessProviderFactory"/> 一并聚合供写入路径消费。</para>
    /// </summary>
    public interface IInsertIdentityDialect
    {
        /// <summary>
        /// 获取 INSERT 语句自增 ID 的取回方式（能力探测，不生成 SQL，结果可缓存）。
        /// <para>能力可能与引擎版本相关（如 SQLite 需 3.35.0+ 才支持 RETURNING），按 <paramref name="serverInfo"/> 判定；
        /// 版本未知时各方言按既定策略返回（如保守降级到 <see cref="InsertIdentityMode.SelectLastInsertId"/>）。</para>
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息，可能为 null 或版本未解析。</param>
        /// <returns>自增 ID 取回方式。</returns>
        InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo);

        /// <summary>
        /// 生成查询最后插入的自增 ID 的 SQL 语句，用于不支持 OUTPUT/RETURNING 子句的数据库。
        /// </summary>
        /// <param name="quotedColumn">自增 ID 列名。</param>
        /// <returns></returns>
        string SelectLastInsertId(string quotedColumn);
    }
}
