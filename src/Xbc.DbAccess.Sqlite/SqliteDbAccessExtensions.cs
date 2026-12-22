using Microsoft.Extensions.DependencyInjection;

namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite DbAccess DI 扩展。
    /// </summary>
    public static class SqliteDbAccessExtensions
    {
        /// <summary>
        /// 注册默认 SQLite DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddSqliteDbAccess(this IServiceCollection services, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(SqliteAccessFactory.CreateSqliteFactory(configure));
        }

        /// <summary>
        /// 注册默认 SQLite DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddSqliteDbAccess(this IServiceCollection services, string connectionString)
        {
            return services.AddDbAccess(SqliteAccessFactory.CreateSqliteFactory(connectionString));
        }

        /// <summary>
        /// 注册命名 SQLite DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddSqliteDbAccess(this IServiceCollection services, string name, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(name, SqliteAccessFactory.CreateSqliteFactory(configure));
        }

        /// <summary>
        /// 注册命名 SQLite DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddSqliteDbAccess(this IServiceCollection services, string name, string connectionString)
        {
            return services.AddDbAccess(name, SqliteAccessFactory.CreateSqliteFactory(connectionString));
        }
    }
}