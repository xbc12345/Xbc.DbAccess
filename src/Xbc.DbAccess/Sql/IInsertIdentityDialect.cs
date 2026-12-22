namespace Xbc.DbAccess
{
    /// <summary>
    /// INSERT 语句自增 ID 的取回方言，探测取回方式并生成取回 SQL。
    /// </summary>
    internal interface IInsertIdentityDialect
    {
        /// <summary>
        /// 获取 INSERT 语句自增 ID 的取回方式，按 <paramref name="serverInfo"/> 探测方言能力（结果可缓存）；版本未知时按方言既定策略返回。
        /// </summary>
        InsertIdentityMode GetInsertIdentityMode(DbServerInfo serverInfo);

        /// <summary>
        /// 生成 <see cref="InsertIdentityMode.SelectLastInsertId"/> 模式的取回 SQL，产物须与 INSERT 在同一连接上执行。
        /// </summary>
        string SelectLastInsertId(string quotedColumn);
    }
}
