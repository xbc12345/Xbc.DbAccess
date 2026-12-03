using Microsoft.Extensions.DependencyInjection;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle DbAccess DI 扩展。
    /// <para>AddOracleDbAccess 各重载转调核心库标准注册结构 AddDbAccess，以 OracleAccessFactory 创建数据库访问实例。</para>
    /// </summary>
    public static class OracleDbAccessExtensions
    {
        /// <summary>
        /// 注册 Oracle DbAccess 服务作为默认数据库。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="configure">连接选项配置委托。</param>
        public static IServiceCollection AddOracleDbAccess(
            this IServiceCollection services,
            Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(configure, OracleAccessFactory.CreateOracleFactory);
        }

        /// <summary>
        /// 注册 Oracle DbAccess 服务作为默认数据库。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="connectionString">连接字符串。</param>
        public static IServiceCollection AddOracleDbAccess(
            this IServiceCollection services,
            string connectionString)
        {
            return services.AddDbAccess(connectionString, OracleAccessFactory.CreateOracleFactory);
        }

        /// <summary>
        /// 注册命名 Oracle DbAccess 服务，用于多数据库场景。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="name">数据库访问工厂名称（唯一标识）。</param>
        /// <param name="configure">连接选项配置委托。</param>
        public static IServiceCollection AddOracleDbAccess(
            this IServiceCollection services,
            string name,
            Action<DbConnectionOptions> configure)
        {
            return services.AddDbAccess(name, configure, OracleAccessFactory.CreateOracleFactory);
        }

        /// <summary>
        /// 注册命名 Oracle DbAccess 服务，用于多数据库场景。
        /// </summary>
        /// <param name="services">服务集合。</param>
        /// <param name="name">数据库访问工厂名称（唯一标识）。</param>
        /// <param name="connectionString">连接字符串。</param>
        public static IServiceCollection AddOracleDbAccess(
            this IServiceCollection services,
            string name,
            string connectionString)
        {
            return services.AddDbAccess(name, connectionString, OracleAccessFactory.CreateOracleFactory);
        }
    }
}