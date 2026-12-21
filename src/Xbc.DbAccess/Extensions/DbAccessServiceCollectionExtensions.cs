using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 提供 DbAccess 的 DI 注册扩展方法，覆盖默认注册与命名注册（多数据库）两条路径，各方言提供程序包的注册扩展转调至此。
    /// </summary>
    public static class DbAccessServiceCollectionExtensions
    {
        /// <summary>
        /// 注册默认 <see cref="IDbAccess"/>，在每个作用域解析时创建，重复注册抛出 <see cref="InvalidOperationException"/>。
        /// </summary>
        public static IServiceCollection AddDbAccess(this IServiceCollection services, IDbAccessFactory factory)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNull(factory, nameof(factory));

            if (services.Any(d => d.ServiceType == typeof(IDbAccessFactory)))
                throw new InvalidOperationException("已注册默认数据库访问工厂，多数据库场景请使用命名注册 AddDbAccess(name, factory)。");

            services.TryAddSingleton(sp =>
            {
                // 首次解析工厂时从容器应用诊断配置（日志接入与慢查询阈值，幂等，显式配置优先）
                DbAccessDiagnostics.ApplyFromContainer(sp);
                return factory;
            });
            services.TryAddScoped(sp => sp.GetRequiredService<IDbAccessFactory>().Create());
            return services;
        }

        /// <summary>
        /// 注册默认 <see cref="IDbAccess"/>，以连接选项配置委托创建工厂，注册行为与 <see cref="AddDbAccess(IServiceCollection,IDbAccessFactory)"/> 一致。
        /// </summary>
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
        /// 注册默认 <see cref="IDbAccess"/>，以连接字符串创建工厂，注册行为与 <see cref="AddDbAccess(IServiceCollection,IDbAccessFactory)"/> 一致。
        /// </summary>
        public static IServiceCollection AddDbAccess(
            this IServiceCollection services,
            string connectionString,
            Func<Action<DbConnectionOptions>, IDbAccessFactory> factoryCreator)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNull(factoryCreator, nameof(factoryCreator));

            return services.AddDbAccess(options => options.ConnectionString = connectionString, factoryCreator);
        }

        /// <summary>
        /// 注册命名 <see cref="IDbAccess"/>，由 <see cref="IDbAccessFactoryRegistry"/> 按名称解析。
        /// </summary>
        public static IServiceCollection AddDbAccess(this IServiceCollection services, string name, IDbAccessFactory factory)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Guard.ThrowIfNull(factory, nameof(factory));

            services.TryAddSingleton<IDbAccessFactoryRegistry>(sp =>
            {
                // 首次解析注册表时从容器应用诊断配置（幂等，显式配置优先）
                DbAccessDiagnostics.ApplyFromContainer(sp);
                return new DbAccessFactoryRegistry(sp.GetServices<NamedDbAccessFactoryRegistration>());
            });

            services.AddSingleton(new NamedDbAccessFactoryRegistration(name, factory));
            return services;
        }

        /// <summary>
        /// 注册命名 <see cref="IDbAccess"/>，由 <see cref="IDbAccessFactoryRegistry"/> 按名称解析。
        /// </summary>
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
        /// 注册命名 <see cref="IDbAccess"/>，由 <see cref="IDbAccessFactoryRegistry"/> 按名称解析。
        /// </summary>
        public static IServiceCollection AddDbAccess(
            this IServiceCollection services,
            string name,
            string connectionString,
            Func<Action<DbConnectionOptions>, IDbAccessFactory> factoryCreator)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Guard.ThrowIfNull(factoryCreator, nameof(factoryCreator));

            return services.AddDbAccess(name, options => options.ConnectionString = connectionString, factoryCreator);
        }

        /// <summary>
        /// 获取指定名称的数据库访问实例，经命名注册表解析工厂创建，实例未注册时抛出异常。
        /// </summary>
        public static IDbAccess GetDbAccess(this IServiceProvider serviceProvider, string name)
        {
            Guard.ThrowIfNull(serviceProvider, nameof(serviceProvider));
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));

            return serviceProvider.GetRequiredService<IDbAccessFactoryRegistry>()
                .GetFactory(name)
                .Create();
        }

        /// <summary>
        /// 配置 <c>DbAccess</c> 诊断选项（慢查询告警阈值），首次解析 <c>IDbAccess</c> 或按名称获取工厂时自动应用。
        /// </summary>
        public static IServiceCollection AddDbAccessDiagnostics(this IServiceCollection services, Action<DbAccessDiagnosticsOptions> configure)
        {
            Guard.ThrowIfNull(services, nameof(services));
            Guard.ThrowIfNull(configure, nameof(configure));

            services.Configure(configure);
            return services;
        }
    }
}