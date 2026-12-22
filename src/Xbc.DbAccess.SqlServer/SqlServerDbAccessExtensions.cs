using Microsoft.Extensions.DependencyInjection;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server DbAccess DI 扩展。
    /// </summary>
    public static class SqlServerDbAccessExtensions
    {
        /// <summary>
        /// 注册默认 SQL Server DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddSqlServerDbAccess(this IServiceCollection services, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(SqlServerAccessFactory.CreateSqlServerFactory(configure));
        }

        /// <summary>
        /// 注册默认 SQL Server DbAccess 服务。
        /// </summary>
        public static IServiceCollection AddSqlServerDbAccess(this IServiceCollection services, string connectionString)
        {
            return services.AddDbAccess(SqlServerAccessFactory.CreateSqlServerFactory(connectionString));
        }

        /// <summary>
        /// 注册命名 SQL Server DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddSqlServerDbAccess(this IServiceCollection services, string name, Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(name, SqlServerAccessFactory.CreateSqlServerFactory(configure));
        }

        /// <summary>
        /// 注册命名 SQL Server DbAccess 服务，用于多数据库场景。
        /// </summary>
        public static IServiceCollection AddSqlServerDbAccess(this IServiceCollection services, string name, string connectionString)
        {
            return services.AddDbAccess(name, SqlServerAccessFactory.CreateSqlServerFactory(connectionString));
        }
    }
}