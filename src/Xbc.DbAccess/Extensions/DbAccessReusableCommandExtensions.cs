namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供可复用命令租约的创建扩展。
    /// </summary>
    public static class DbAccessReusableCommandExtensions
    {
        /// <summary>
        /// 创建可复用命令租约，供重复执行 SQL 时复用命令对象与参数组。
        /// <para>注意：自定义 <see cref="IDbAccess"/> 实现无租约能力，返回 null，调用方可按无租约的独立执行路径处理。</para>
        /// </summary>
        public static ReusableCommand CreateReusableCommand(this IDbAccess dbAccess)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            if (dbAccess is not DbAccess concrete)
                return null;

            if (concrete.IsDisposed)
                throw new ObjectDisposedException(nameof(DbAccess));

            return new ReusableCommand(concrete);
        }
    }
}
