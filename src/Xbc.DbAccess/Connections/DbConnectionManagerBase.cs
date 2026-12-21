using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接管理器基类，为非池化与池化管理器提供共用的协作对象（连接选项、提供程序工厂、连接追踪器）与创建并打开连接的通用流程。
    /// </summary>
    internal abstract class DbConnectionManagerBase : DisposableBase, IDbConnectionManager, IInternalDbConnectionManager
    {
        protected readonly DbConnectionOptions connectionOptions;
        protected readonly DbProviderFactory providerFactory;
        protected readonly IDbConnectionTracker connectionTracker;

        /// <inheritdoc />
        public Guid ManagerId { get; } = Guid.NewGuid();

        /// <inheritdoc />
        public string ConnectionString => connectionOptions.ConnectionString;

        /// <inheritdoc />
        public IDbConnectionTracker ConnectionTracker => connectionTracker;

        public DbConnectionManagerBase(DbConnectionOptions connectionOptions, DbProviderFactory providerFactory, IDbConnectionTracker connectionTracker)
        {
            this.connectionOptions = connectionOptions ?? throw new ArgumentNullException(nameof(connectionOptions));
            this.providerFactory = providerFactory ?? throw new ArgumentNullException(nameof(providerFactory));
            this.connectionTracker = connectionTracker ?? throw new ArgumentNullException(nameof(connectionTracker));
        }

        /// <inheritdoc />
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

        /// <inheritdoc />
        public abstract void Release(DbConnection connection);

        /// <inheritdoc />
        public abstract IDbConnectionStatistics GetStatistics();
    }
}
