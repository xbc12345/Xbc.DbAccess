using System.Data.Common;

#if NETFRAMEWORK
using System.Data.SqlClient;
#else
using Microsoft.Data.SqlClient;
#endif

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 参数构建器。
    /// <para>参数前缀为 "@"；变长字符串与二进制输出参数默认 Size 取 -1，按 NVARCHAR(MAX)/VARBINARY(MAX) 绑定。</para>
    /// </summary>
    internal sealed class SqlParameterBuilder : DbParameterBuilderBase
    {
        /// <summary>
        /// SQL Server 参数构建器实例。
        /// </summary>
        public static readonly SqlParameterBuilder Instance = new SqlParameterBuilder();

        /// <summary>
        /// SQL Server 数据库提供程序工厂。
        /// </summary>
        public override DbProviderFactory ProviderFactory => SqlClientFactory.Instance;

        /// <summary>
        /// SQL Server 变长字符串与二进制输出参数默认 Size 取 -1，
        /// 按 NVARCHAR(MAX)/VARBINARY(MAX) 绑定，长输出不被默认长度截断。
        /// </summary>
        protected override int DefaultVariableLengthOutputSize => -1;

        /// <summary>
        /// 二进制输出参数默认 Size 同取 -1，按 VARBINARY(MAX) 绑定，长输出不被默认长度截断。
        /// </summary>
        protected override int DefaultBinaryOutputSize => -1;

        /// <summary>
        /// 初始化 SQL Server 参数构建器。SQL Server 参数前缀为 "@"。
        /// </summary>
        private SqlParameterBuilder() : base("@")
        {
        }
    }
}
