namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 乐观并发冲突异常，配置了并发令牌列的实体在进行更新/删除时，若数据库返回 0 行命中（行不存在或令牌已被并发修改）抛出。
    /// </summary>
    public sealed class DbConcurrencyException : Exception
    {
        public DbConcurrencyException()
        {
        }

        public DbConcurrencyException(string message)
            : base(message)
        {
        }

        public DbConcurrencyException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
