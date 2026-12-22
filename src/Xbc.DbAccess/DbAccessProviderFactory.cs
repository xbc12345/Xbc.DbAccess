using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库方言组件集，提供特定数据库的差异组件，新增方言继承本类并提供各组件实现。
    /// </summary>
    public abstract class DbAccessProviderFactory
    {
        /// <summary>
        /// 提供程序工厂。
        /// </summary>
        public abstract DbProviderFactory DbProviderFactory { get; }

        /// <summary>
        /// 参数构建器。
        /// </summary>
        public abstract IDbParameterBuilder ParameterBuilder { get; }

        /// <summary>
        /// SQL 构建器。
        /// </summary>
        internal abstract ISqlBuilder SqlBuilder { get; }

        /// <summary>
        /// SQL 方言。
        /// </summary>
        internal abstract ISqlDialect SqlDialect { get; }

        /// <summary>
        /// 原生批量插入器。
        /// </summary>
        public virtual IDbBulkInserter BulkInserter => null;

        /// <summary>
        /// 对指定的命令执行提供程序级配置。
        /// </summary>
        public virtual void ConfigureCommand(DbCommand command)
        {
        }
    }
}
