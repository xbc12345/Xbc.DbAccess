using Microsoft.Extensions.DependencyInjection;

namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL DbAccess DI 扩展。
    /// </summary>
    public static class MySqlDbAccessExtensions
    {
        /// <summary>
        /// 注册默认 MySQL DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddMySqlDbAccess(this IServiceCollection services, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(MySqlAccessFactory.CreateMySqlFactory(configure));
        }

        /// <summary>
        /// 注册默认 MySQL DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddMySqlDbAccess(this IServiceCollection services, string connectionString)
        {
            return services.AddDbAccess(MySqlAccessFactory.CreateMySqlFactory(connectionString));
        }

        /// <summary>
        /// 注册命名 MySQL DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddMySqlDbAccess(this IServiceCollection services, string name, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(name, MySqlAccessFactory.CreateMySqlFactory(configure));
        }

        /// <summary>
        /// 注册命名 MySQL DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddMySqlDbAccess(this IServiceCollection services, string name, string connectionString)
        {
            return services.AddDbAccess(name, MySqlAccessFactory.CreateMySqlFactory(connectionString));
        }
    }
}