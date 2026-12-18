using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccessFactory"/> 提供创建原生连接的扩展方法。
    /// </summary>
    public static class DbAccessFactoryExtensions
    {
        /// <summary>
        /// 创建原生提供程序连接，连接字符串取自工厂配置，打开与释放由调用方负责。
        /// </summary>
        public static DbConnection CreateNativeConnection(this IDbAccessFactory factory)
        {
            Guard.ThrowIfNull(factory, nameof(factory));

            var connection = factory.ProviderFactory.DbProviderFactory.CreateConnection();
            if (connection != null)
                connection.ConnectionString = factory.ConnectionManager.ConnectionString;

            return connection;
        }
    }
}
