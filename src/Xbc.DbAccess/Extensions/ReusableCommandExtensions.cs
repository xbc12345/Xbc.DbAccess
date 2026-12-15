namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供可复用命令租约的创建扩展，具体能力定义在 <see cref="DbAccess"/> 上。
    /// </summary>
    internal static class ReusableCommandExtensions
    {
        /// <summary>
        /// 创建可复用命令租约（内部 API，供实体层批量写入使用）。
        /// <para>自定义 <see cref="IDbAccess"/> 实现（非 <see cref="DbAccess"/>）返回 null，调用方按无租约的独立执行路径处理。</para>
        /// </summary>
        internal static ReusableCommand CreateReusableCommand(this IDbAccess dbAccess)
            => (dbAccess as DbAccess)?.CreateReusableCommand();
    }
}
