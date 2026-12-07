using Microsoft.Extensions.DependencyInjection;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库访问工厂注册表，用于多数据库场景下按名称注册与解析 <see cref="IDbAccessFactory"/>。
    /// <para>通过 DI（<see cref="DbAccessServiceCollectionExtensions.AddDbAccess(IServiceCollection, string, IDbAccessFactory)"/> 等重载）创建的注册表在容器释放时统一释放所辖工厂（登记即托管），
    /// 调用方无需自行释放；经 <see cref="Register"/> 运行期登记的工厂同样纳入释放范围。</para>
    /// </summary>
    public interface IDbAccessFactoryRegistry
    {
        /// <summary>
        /// 获取所有已注册的数据库访问工厂名称。
        /// </summary>
        IEnumerable<string> Names { get; }

        /// <summary>
        /// 注册命名数据库访问工厂，名称已存在时抛出异常。
        /// </summary>
        /// <param name="name">数据库访问工厂名称。</param>
        /// <param name="factory">数据库访问工厂实例。</param>
        void Register(string name, IDbAccessFactory factory);

        /// <summary>
        /// 按名称获取数据库访问工厂，名称不存在时抛出异常。
        /// </summary>
        /// <param name="name">数据库访问工厂名称。</param>
        IDbAccessFactory GetFactory(string name);
    }
}
