using System.Text.RegularExpressions;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库访问工厂基类，创建 <see cref="IDbAccess"/> 实例并缓存数据库服务器信息。
    /// </summary>
    public abstract class DbAccessFactoryBase : DisposableBase, IDbAccessFactory
    {
        private readonly object serverInfoLock = new object();
        private Task<DbServerInfo> cachedServerInfoTask;
        protected readonly DbConnectionOptions connectionOptions;
        protected readonly IDbConnectionManager connectionManager;
        private protected readonly IDbConnectionTracker connectionTracker;

        /// <inheritdoc />
        public abstract DbAccessProviderFactory ProviderFactory { get; }

        /// <inheritdoc />
        public IDbConnectionManager ConnectionManager => connectionManager;

        protected DbAccessFactoryBase(DbConnectionOptions connectionOptions)
        {
            this.connectionOptions = connectionOptions ?? throw new ArgumentNullException(nameof(connectionOptions));

            // 选项约束在工厂创建时统一校验，非法配置尽早抛出
            connectionOptions.Validate();

            // 追踪启用时记录状态转换，否则空实现
            connectionTracker = connectionOptions.EnableConnectionTracking
                ? new DefaultDbConnectionTracker(connectionOptions.RecordStackTrace)
                : new NullDbConnectionTracker();

            // 池启用时入池复用，否则非池化管理器
            connectionManager = connectionOptions.PoolOptions?.Enabled == true
                ? new PoolingDbConnectionManager(connectionOptions, ProviderFactory.DbProviderFactory, connectionTracker, ProviderFactory.SqlDialect)
                : new DefaultDbConnectionManager(connectionOptions, ProviderFactory.DbProviderFactory, connectionTracker);

            // 任一可观测能力启用时注册到全局注册表：池仪表读活状态统计、泄漏仪表与泄漏快照读追踪数据，各自按启用能力产出
            if (connectionOptions.EnableStatistics || connectionOptions.EnableConnectionTracking)
            {
                DbAccessManagerRegistry.RegisterManager(
                    (IInternalDbConnectionManager)connectionManager,
                    DbAccessMetrics.GetProviderName(ProviderFactory.DbProviderFactory));
            }
        }

        /// <inheritdoc />
        public Task<DbServerInfo> GetServerInfoAsync()
        {
            lock (serverInfoLock)
            {
                // 探测任务以 CancellationToken.None 启动：缓存任务被多个调用者共享，绑定首个调用者的令牌会波及他人取消；
                // 失败与已取消的任务不缓存（暂时性故障不固化），下次调用重新探测
                if (cachedServerInfoTask == null || cachedServerInfoTask.IsFaulted || cachedServerInfoTask.IsCanceled)
                    cachedServerInfoTask = GetDbServerInfoAsync(CancellationToken.None);

                return cachedServerInfoTask;
            }
        }

        /// <summary>
        /// 获取数据库服务器信息。
        /// </summary>
        protected virtual async Task<DbServerInfo> GetDbServerInfoAsync(CancellationToken cancellationToken = default)
        {
            var connection = await connectionManager.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
            var serverInfo = new DbServerInfo();

            try
            {
                serverInfo.ServerVersion = connection.ServerVersion;
                serverInfo.DataSource = connection.DataSource;
                serverInfo.Database = connection.Database;

                if (TryParseServerVersion(serverInfo.ServerVersion, out int major, out int minor, out int revision))
                {
                    serverInfo.MajorVersion = major;
                    serverInfo.MinorVersion = minor;
                    serverInfo.RevisionVersion = revision;
                }
            }
            catch (Exception ex)
            {
                // 读取失败时返回默认值（MajorVersion==0），记录日志避免无声改变方言按版本判定的路径
                DbAccessDiagnosticLog.Error(nameof(DbAccessFactoryBase), "读取数据库服务器信息时发生异常：{Exception}。", ex);
            }
            finally
            {
                connectionManager.Release(connection);
            }

            return serverInfo;
        }

        /// <summary>
        /// 尝试从版本字符串解析版本号，格式为 major.minor.revision 或 major.minor。
        /// </summary>
        protected virtual bool TryParseServerVersion(string versionString, out int major, out int minor, out int revision)
        {
            major = 0;
            minor = 0;
            revision = 0;

            if (string.IsNullOrEmpty(versionString))
                return false;

            try
            {
                // 若版本字符串不是该格式，需要由子类自己实现解析
                var versionRegex = new Regex(@"(\d+)\.(\d+)(?:\.(\d+))?");
                Match match = versionRegex.Match(versionString);

                if (match.Success)
                {
                    major = int.Parse(match.Groups[1].Value);
                    minor = int.Parse(match.Groups[2].Value);

                    if (match.Groups[3].Success && !string.IsNullOrEmpty(match.Groups[3].Value))
                        revision = int.Parse(match.Groups[3].Value);

                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <inheritdoc />
        public IDbAccess Create()
        {
            ThrowIfDisposed();
            return new DbAccess(this, connectionTracker);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 注销连接管理器的指标采集注册，与构造时的注册条件对称
                if (connectionOptions.EnableStatistics || connectionOptions.EnableConnectionTracking)
                    DbAccessManagerRegistry.UnregisterManager(connectionManager.ManagerId);

                (connectionManager as IDisposable)?.Dispose();
            }
        }
    }
}
