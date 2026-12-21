using System.Collections.Concurrent;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// <see cref="IDbAccessFactoryRegistry"/> 的默认实现，重名注册与解析未知名称时抛出异常。
    /// <para>释放时统一释放所辖全部工厂（含运行期登记的），与随容器释放的语义一致。</para>
    /// </summary>
    internal sealed class DbAccessFactoryRegistry : IDbAccessFactoryRegistry, IDisposable
    {
        private readonly ConcurrentDictionary<string, IDbAccessFactory> factories
            = new ConcurrentDictionary<string, IDbAccessFactory>(StringComparer.Ordinal);

        /// <inheritdoc />
        public IEnumerable<string> Names => factories.Keys;

        /// <summary>
        /// 创建命名工厂注册表并收集所有命名注册项（通过从 DI 容器注入）。
        /// </summary>
        public DbAccessFactoryRegistry(IEnumerable<NamedDbAccessFactoryRegistration> registrations)
        {
            foreach (var registration in registrations)
            {
                if (registration == null)
                    continue;

                if (!factories.TryAdd(registration.Name, registration.Factory))
                    throw new InvalidOperationException($"名为 '{registration.Name}' 的数据库访问工厂已存在。");
            }
        }

        /// <inheritdoc />
        public void Register(string name, IDbAccessFactory factory)
        {
            if (!factories.TryAdd(name, factory))
                throw new InvalidOperationException($"名为 '{name}' 的数据库访问工厂已存在。");
        }

        /// <inheritdoc />
        public IDbAccessFactory GetFactory(string name)
        {
            if (factories.TryGetValue(name, out var factory))
            {
                // 已释放的工厂提前抛出明确异常，避免实例延迟到首次执行才抛 ObjectDisposedException
                if (factory is DbAccessFactoryBase factoryBase && factoryBase.IsDisposed)
                    throw new ObjectDisposedException($"名为 '{name}' 的数据库访问工厂已释放。");

                return factory;
            }

            throw new InvalidOperationException($"未找到名为 '{name}' 的数据库访问工厂。");
        }

        /// <summary>
        /// 释放注册表并统一释放所辖全部工厂。
        /// </summary>
        public void Dispose()
        {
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
