using Microsoft.Extensions.DependencyInjection;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server DbAccess DI 扩展。
    /// <para>AddSqlServerDbAccess 各重载转调核心库标准注册结构 AddDbAccess，以 SqlServerAccessFactory 创建数据库访问实例。</para>
    /// </summary>
    public static class SqlServerDbAccessExtensions
    {
        /// <summary>
        /// 注册 SQL Server DbAccess 服务作为默认数据库。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="configure">连接选项配置委托。</param>
        public static IServiceCollection AddSqlServerDbAccess(
            this IServiceCollection services,
            Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(configure, SqlServerAccessFactory.CreateSqlServerFactory);
        }

        /// <summary>
        /// 注册 SQL Server DbAccess 服务作为默认数据库。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="connectionString">连接字符串。</param>
        public static IServiceCollection AddSqlServerDbAccess(
            this IServiceCollection services,
            string connectionString)
        {
            return services.AddDbAccess(connectionString, SqlServerAccessFactory.CreateSqlServerFactory);
        }

        /// <summary>
        /// 注册命名 SQL Server DbAccess 服务，用于多数据库场景。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="name">数据库访问工厂名称（唯一标识）。</param>
        /// <param name="configure">连接选项配置委托。</param>
        public static IServiceCollection AddSqlServerDbAccess(
            this IServiceCollection services,
            string name,
            Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(name, configure, SqlServerAccessFactory.CreateSqlServerFactory);
        }

        /// <summary>
        /// 注册命名 SQL Server DbAccess 服务，用于多数据库场景。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="name">数据库访问工厂名称（唯一标识）。</param>
        /// <param name="connectionString">连接字符串。</param>
        public static IServiceCollection AddSqlServerDbAccess(
            this IServiceCollection services,
            string name,
            string connectionString)
        {
            return services.AddDbAccess(name, connectionString, SqlServerAccessFactory.CreateSqlServerFactory);
        }
    }
}