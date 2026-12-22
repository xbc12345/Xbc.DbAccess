using Microsoft.Extensions.DependencyInjection;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle DbAccess DI 扩展。
    /// </summary>
    public static class OracleDbAccessExtensions
    {
        /// <summary>
        /// 注册默认 Oracle DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddOracleDbAccess(this IServiceCollection services, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(OracleAccessFactory.CreateOracleFactory(configure));
        }

        /// <summary>
        /// 注册默认 Oracle DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddOracleDbAccess(this IServiceCollection services, string connectionString)
        {
            return services.AddDbAccess(OracleAccessFactory.CreateOracleFactory(connectionString));
        }

        /// <summary>
        /// 注册命名 Oracle DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddOracleDbAccess(this IServiceCollection services, string name, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(name, OracleAccessFactory.CreateOracleFactory(configure));
        }

        /// <summary>
        /// 注册命名 Oracle DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddOracleDbAccess(this IServiceCollection services, string name, string connectionString)
        {
            return services.AddDbAccess(name, OracleAccessFactory.CreateOracleFactory(connectionString));
        }
    }
}