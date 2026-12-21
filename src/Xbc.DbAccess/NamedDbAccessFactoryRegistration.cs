namespace Xbc.DbAccess
{
    /// <summary>
    /// 命名数据库访问工厂注册项，用于 DI 容器收集所有命名工厂。
    /// </summary>
    internal sealed class NamedDbAccessFactoryRegistration
    {
        /// <summary>
        /// 数据库访问工厂名称。
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 数据库访问工厂。
        /// </summary>
        public IDbAccessFactory Factory { get; }

        public NamedDbAccessFactoryRegistration(string name, IDbAccessFactory factory)
        {
            Name = name;
            Factory = factory;
        }
    }
}
