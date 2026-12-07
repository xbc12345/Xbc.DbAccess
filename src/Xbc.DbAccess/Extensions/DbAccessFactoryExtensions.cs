using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccessFactory"/> 提供原生连接创建扩展。
    /// </summary>
    public static class DbAccessFactoryExtensions
    {
        /// <summary>
        /// 创建框架体系外的原生提供程序连接，连接串取自工厂配置、未打开，打开与释放由调用方负责。
        /// <para>不参与连接池、追踪与事务协调。需要框架托管连接时，请改用 <see cref="IDbAccessFactory.Create"/> 创建的 <see cref="IDbAccess"/>。</para>
        /// </summary>
        /// <param name="factory">数据库访问工厂。</param>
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
