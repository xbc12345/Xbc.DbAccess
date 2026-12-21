namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库访问工厂注册表，用于多数据库场景下按名称注册与解析 <see cref="IDbAccessFactory"/>。
    /// </summary>
    public interface IDbAccessFactoryRegistry
    {
        /// <summary>
        /// 获取所有已注册的工厂名称。
        /// </summary>
        IEnumerable<string> Names { get; }

        /// <summary>
        /// 注册指定名称的工厂。
        /// </summary>
        void Register(string name, IDbAccessFactory factory);

        /// <summary>
        /// 获取指定名称的工厂。
        /// </summary>
        IDbAccessFactory GetFactory(string name);
    }
}
