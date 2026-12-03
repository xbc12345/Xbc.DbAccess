using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接管理器的内部视图，在 <see cref="IDbConnectionManager"/> 之上暴露连接追踪器，仅框架内部可见。
    /// </summary>
    internal interface IInternalDbConnectionManager : IDbConnectionManager
    {
        /// <summary>
        /// 连接追踪器。
        /// </summary>
        IDbConnectionTracker ConnectionTracker { get; }
    }
}
