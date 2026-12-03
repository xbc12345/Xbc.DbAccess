using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// DbAccess 通用 DI 注册扩展，封装默认注册与命名注册的标准结构，各方言提供程序包的扩展方法转调至此。
    /// </summary>
    public static class DbAccessServiceCollectionExtensions
    {
        /// <summary>
        /// 注册默认数据库（单例），<see cref="IDbAccess"/> 在每个作用域解析时创建，重复注册抛出 <see cref="InvalidOperationException"/>。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="factory">数据库访问工厂，由方言提供程序包创建。</param>
        public static IServiceCollection AddDbAccess(
            this IServiceCollection services,
            IDbAccessFactory factory)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNull(factory, nameof(factory));

            // 工厂实例携带连接池定时器与指标注册，静默丢弃会滞留资源并污染泄漏指标，重复注册直接抛出
            if (services.Any(d => d.ServiceType == typeof(IDbAccessFactory)))
                throw new InvalidOperationException("已注册默认数据库访问工厂，多数据库场景请使用命名注册 AddDbAccess(name, factory)。");

            // 首次解析工厂时从容器自动应用诊断配置（日志接入与慢查询阈值，幂等，显式配置优先）
            services.TryAddSingleton(sp =>
            {
                DbAccessDiagnosticLog.ApplyFromContainer(sp);
                DbAccessMetrics.ApplyFromContainer(sp);
                return factory;
            });

            services.TryAddScoped(sp => sp.GetRequiredService<IDbAccessFactory>().Create());
            return services;
        }

        /// <summary>
        /// 注册默认数据库（单例），以连接选项配置委托创建工厂，注册行为与工厂重载一致。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="configure">连接选项配置委托。</param>
        /// <param name="factoryCreator">工厂创建委托（如 MySqlAccessFactory.CreateMySqlFactory）。</param>
        public static IServiceCollection AddDbAccess(
            this IServiceCollection services,
            Action<DbConnectionOptions> configure,
            Func<Action<DbConnectionOptions>, IDbAccessFactory> factoryCreator)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNull(configure, nameof(configure));
            Guard.ThrowIfNull(factoryCreator, nameof(factoryCreator));

            return services.AddDbAccess(factoryCreator(configure));
        }

        /// <summary>
        /// 注册默认数据库（单例），以连接字符串创建工厂，注册行为与工厂重载一致。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="connectionString">连接字符串。</param>
        /// <param name="factoryCreator">工厂创建委托（如 MySqlAccessFactory.CreateMySqlFactory）。</param>
        public static IServiceCollection AddDbAccess(
            this IServiceCollection services,
            string connectionString,
            Func<Action<DbConnectionOptions>, IDbAccessFactory> factoryCreator)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));
            Guard.ThrowIfNull(factoryCreator, nameof(factoryCreator));

            return services.AddDbAccess(options => options.ConnectionString = connectionString, factoryCreator);
        }

        /// <summary>
        /// 注册命名 DbAccess 服务用于多数据库场景，将工厂注册为命名项，由 <see cref="IDbAccessFactoryRegistry"/> 按名称解析。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="name">数据库访问工厂名称（唯一标识）。</param>
        /// <param name="factory">数据库访问工厂，由方言提供程序包创建。</param>
        public static IServiceCollection AddDbAccess(
            this IServiceCollection services,
            string name,
            IDbAccessFactory factory)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Guard.ThrowIfNull(factory, nameof(factory));

            services.TryAddSingleton<IDbAccessFactoryRegistry>(sp =>
            {
                // 首次解析工厂提供程序时从容器自动应用诊断配置（日志接入与慢查询阈值，幂等，显式配置优先）
                DbAccessDiagnosticLog.ApplyFromContainer(sp);
                DbAccessMetrics.ApplyFromContainer(sp);
                return new DbAccessFactoryRegistry(sp.GetServices<NamedDbAccessFactoryRegistration>());
            });

            services.AddSingleton(new NamedDbAccessFactoryRegistration(name, factory));
            return services;
        }

        /// <summary>
        /// 注册命名 DbAccess 服务用于多数据库场景，将工厂注册为命名项，由 <see cref="IDbAccessFactoryRegistry"/> 按名称解析。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="name">数据库访问工厂名称（唯一标识）。</param>
        /// <param name="configure">连接选项配置委托。</param>
        /// <param name="factoryCreator">工厂创建委托（如 MySqlAccessFactory.CreateMySqlFactory）。</param>
        public static IServiceCollection AddDbAccess(
            this IServiceCollection services,
            string name,
            Action<DbConnectionOptions> configure,
            Func<Action<DbConnectionOptions>, IDbAccessFactory> factoryCreator)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Guard.ThrowIfNull(configure, nameof(configure));
            Guard.ThrowIfNull(factoryCreator, nameof(factoryCreator));

            return services.AddDbAccess(name, factoryCreator(configure));
        }

        /// <summary>
        /// 注册命名 DbAccess 服务用于多数据库场景，将工厂注册为命名项，由 <see cref="IDbAccessFactoryRegistry"/> 按名称解析。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="name">数据库访问工厂名称（唯一标识）。</param>
        /// <param name="connectionString">连接字符串。</param>
        /// <param name="factoryCreator">工厂创建委托（如 MySqlAccessFactory.CreateMySqlFactory）。</param>
        public static IServiceCollection AddDbAccess(
            this IServiceCollection services,
            string name,
            string connectionString,
            Func<Action<DbConnectionOptions>, IDbAccessFactory> factoryCreator)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Guard.ThrowIfNullOrWhiteSpace(connectionString, nameof(connectionString));
            Guard.ThrowIfNull(factoryCreator, nameof(factoryCreator));

            return services.AddDbAccess(name, options => options.ConnectionString = connectionString, factoryCreator);
        }

        /// <summary>
        /// 配置 DbAccess 指标选项（如慢查询告警阈值），与任一 <c>AddDbAccess</c> 重载搭配使用，首次解析数据库访问工厂或命名工厂提供程序时自动应用。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="configure">指标选项配置委托。</param>
        public static IServiceCollection AddDbAccessMetrics(
            this IServiceCollection services,
            Action<DbAccessMetricsOptions> configure)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNull(configure, nameof(configure));

            services.Configure(configure);
            return services;
        }
    }
}