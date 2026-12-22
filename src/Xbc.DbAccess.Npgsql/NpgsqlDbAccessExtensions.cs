using Microsoft.Extensions.DependencyInjection;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL DbAccess DI 扩展。
    /// </summary>
    public static class NpgsqlDbAccessExtensions
    {
        /// <summary>
        /// 注册默认 Npgsql DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddNpgsqlDbAccess(this IServiceCollection services, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(NpgsqlAccessFactory.CreateNpgsqlFactory(configure));
        }

        /// <summary>
        /// 注册默认 Npgsql DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddNpgsqlDbAccess(this IServiceCollection services, string connectionString)
        {
            return services.AddDbAccess(NpgsqlAccessFactory.CreateNpgsqlFactory(connectionString));
        }

        /// <summary>
        /// 注册命名 Npgsql DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddNpgsqlDbAccess(this IServiceCollection services, string name, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(name, NpgsqlAccessFactory.CreateNpgsqlFactory(configure));
        }

        /// <summary>
        /// 注册命名 Npgsql DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddNpgsqlDbAccess(this IServiceCollection services, string name, string connectionString)
        {
            return services.AddDbAccess(name, NpgsqlAccessFactory.CreateNpgsqlFactory(connectionString));
        }
    }
}