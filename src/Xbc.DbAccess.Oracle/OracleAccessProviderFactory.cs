using Oracle.ManagedDataAccess.Client;
using System.Data.Common;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 数据库方言组件集。
    /// </summary>
    public sealed class OracleAccessProviderFactory : DbAccessProviderFactory
    {
        /// <summary>
        /// Oracle 数据库方言组件集实例。
        /// </summary>
        public static readonly OracleAccessProviderFactory Instance = new OracleAccessProviderFactory();

        /// <summary>
        /// 类型初始化时将 ODP.NET 全局默认设为按名称绑定，生效范围为进程内所有 OracleCommand（含使用方手工创建的命令），
        /// 与 <see cref="ConfigureCommand"/> 的实例级配置互为双保险。
        /// </summary>
        static OracleAccessProviderFactory()
        {
            OracleConfiguration.BindByName = true;
        }

        /// <inheritdoc />
        public override DbProviderFactory DbProviderFactory => OracleClientFactory.Instance;

        /// <inheritdoc />
        public override IDbParameterBuilder ParameterBuilder => OracleParameterBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlBuilder SqlBuilder => OracleSqlBuilder.Instance;

        /// <inheritdoc />
        internal override ISqlDialect SqlDialect => OracleDialect.Instance;

        /// <inheritdoc />
        /// <remarks>基于 ODP.NET 的数组绑定 ArrayBind。</remarks>
        public override IDbBulkInserter BulkInserter => OracleBulkInserter.Instance;

        /// <inheritdoc />
        /// <remarks>启用 BindByName 按名称绑定（默认按占位符顺序绑定会错绑值），并剥除参数名的前导冒号
        /// （按名绑定下带冒号参数名会报 ORA-01008）；不在参数构建器内剥除，RETURNING INTO 拼接 SQL 依赖带冒号写法。</remarks>
        public override void ConfigureCommand(DbCommand command)
        {
            if (command is OracleCommand oracleCommand)
            {
                oracleCommand.BindByName = true;

                var parameterPrefix = OracleParameterBuilder.Instance.ParameterPrefix;
                foreach (OracleParameter parameter in oracleCommand.Parameters)
                {
                    if (parameter.ParameterName != null && parameter.ParameterName.StartsWith(parameterPrefix, StringComparison.Ordinal))
                        parameter.ParameterName = parameter.ParameterName.Substring(parameterPrefix.Length);
                }
            }
        }

        private OracleAccessProviderFactory()
        {
        }
    }
}
