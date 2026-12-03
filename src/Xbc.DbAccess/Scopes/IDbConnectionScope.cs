namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接作用域，在作用域内的执行的多个操作共享同一个连接。
    /// </summary>
    public interface IDbConnectionScope : IDisposable
    {
        /// <summary>
        /// 作用域唯一标识。
        /// </summary>
        Guid ScopeId { get; }

        /// <summary>
        /// 是否在作用域释放时自动释放连接。
        /// </summary>
        bool ManageConnection { get; }
    }
}
