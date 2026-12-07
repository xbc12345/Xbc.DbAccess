using System.Collections.Concurrent;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// <see cref="IDbAccessFactoryRegistry"/> 的默认实现，以名称索引维护工厂注册的注册表，重名注册与解析未知名称时抛出异常。
    /// <para>登记即托管：注册表释放时统一释放所辖全部工厂（含运行期 <see cref="Register"/> 登记的），与默认注册随容器释放的语义一致。</para>
    /// </summary>
    internal sealed class DbAccessFactoryRegistry : IDbAccessFactoryRegistry, IDisposable
    {
        private readonly ConcurrentDictionary<string, IDbAccessFactory> factories
            = new ConcurrentDictionary<string, IDbAccessFactory>(StringComparer.Ordinal);

        /// <inheritdoc />
        public IEnumerable<string> Names => factories.Keys;

        /// <summary>
        /// 创建命名工厂注册表并收集所有命名注册项。
        /// </summary>
        /// <param name="registrations">命名数据库访问工厂注册项集合（通常由 DI 容器注入），不可为 null。</param>
        public DbAccessFactoryRegistry(IEnumerable<NamedDbAccessFactoryRegistration> registrations)
        {
            Guard.ThrowIfNull(registrations, nameof(registrations));

            foreach (var registration in registrations)
            {
                if (registration == null)
                    continue;

                if (!factories.TryAdd(registration.Name, registration.Factory))
                    throw new InvalidOperationException($"已存在同名的数据库访问工厂: {registration.Name}。");
            }
        }

        /// <inheritdoc />
        public void Register(string name, IDbAccessFactory factory)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Guard.ThrowIfNull(factory, nameof(factory));

            if (!factories.TryAdd(name, factory))
                throw new InvalidOperationException($"已存在同名的数据库访问工厂: {name}。");
        }

        /// <inheritdoc />
        public IDbAccessFactory GetFactory(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));

            if (factories.TryGetValue(name, out var factory))
            {
                // 已释放的工厂提前抛出明确异常，避免实例延迟到首次执行才抛 ObjectDisposedException
                if (factory is DbAccessFactoryBase factoryBase && factoryBase.IsDisposed)
                    throw new InvalidOperationException($"名为 '{name}' 的数据库访问工厂已释放，无法创建数据库访问实例。");

                return factory;
            }

            throw new InvalidOperationException($"未找到名为 '{name}' 的数据库访问工厂。");
        }

        /// <summary>
        /// 释放注册表并统一释放所辖全部工厂；单个工厂释放失败记录日志后继续，不阻断其余工厂的释放。
        /// </summary>
        public void Dispose()
        {
            // Values 为快照枚举，与并发 Register 互不干扰；工厂自身的幂等释放保证与容器直接释放的重复释放安全
            foreach (var factory in factories.Values)
            {
                try
                {
                    factory.Dispose();
                }
                catch (Exception ex)
                {
                    DbAccessDiagnosticLog.Error(nameof(DbAccessFactoryRegistry), "释放数据库访问工厂时发生异常：{Exception}。", ex);
                }
            }

            factories.Clear();
        }
    }
}
