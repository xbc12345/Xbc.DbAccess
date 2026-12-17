using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接管理器基类，为非池化与池化管理器提供共用的协作对象（连接选项、提供程序工厂、连接追踪器）与创建并打开连接的通用流程。
    /// </summary>
    internal abstract class DbConnectionManagerBase : DisposableBase, IDbConnectionManager, IInternalDbConnectionManager
    {
        /// <summary>
        /// 连接选项。
        /// </summary>
        protected readonly DbConnectionOptions connectionOptions;

        /// <summary>
        /// 提供程序工厂。
        /// </summary>
        protected readonly DbProviderFactory providerFactory;

        /// <summary>
        /// 连接追踪器。
        /// </summary>
        protected readonly IDbConnectionTracker connectionTracker;

        /// <summary>
        /// 管理器唯一标识。
        /// </summary>
        public Guid ManagerId { get; } = Guid.NewGuid();

        /// <summary>
        /// 连接字符串。
        /// </summary>
        public string ConnectionString => connectionOptions.ConnectionString;

        /// <summary>
        /// 连接追踪器。
        /// </summary>
        public IDbConnectionTracker ConnectionTracker => connectionTracker;

        /// <summary>
        /// 初始化连接管理器基类实例。
        /// </summary>
        public DbConnectionManagerBase(DbConnectionOptions connectionOptions, DbProviderFactory providerFactory, IDbConnectionTracker connectionTracker)
        {
            this.connectionOptions = connectionOptions ?? throw new ArgumentNullException(nameof(connectionOptions));
            this.providerFactory = providerFactory ?? throw new ArgumentNullException(nameof(providerFactory));
            this.connectionTracker = connectionTracker ?? throw new ArgumentNullException(nameof(connectionTracker));
        }

        /// <summary>
        /// 获取或创建连接。
        /// </summary>
        public abstract Task<DbConnection> GetOrCreateAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 创建并打开一个连接。
        /// </summary>
        protected async Task<DbConnectionWrapper> CreateAndOpenConnectionAsync(CancellationToken cancellationToken)
        {
            var connection = CreateDbConnectionWrapper();
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // 打开失败的连接静默销毁，不触发生命周期结束事件
                connection.DisposeInternal();
                throw;
            }

            return connection;
        }

        /// <summary>
        /// 创建连接包装器实例。
        /// </summary>
        protected abstract DbConnectionWrapper CreateDbConnectionWrapper();

        /// <summary>
        /// 释放指定的连接。
        /// </summary>
        public abstract void Release(DbConnection connection);

        /// <summary>
        /// 获取连接统计信息。
        /// </summary>
        public abstract IDbConnectionStatistics GetStatistics();
    }
}
