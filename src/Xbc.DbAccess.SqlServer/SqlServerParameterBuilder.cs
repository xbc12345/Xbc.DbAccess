using System.Data.Common;

namespace Xbc.DbAccess.SqlServer
{
    /// <summary>
    /// SQL Server 参数构建器，参数前缀为 "@"。
    /// </summary>
    internal sealed class SqlServerParameterBuilder : DbParameterBuilderBase
    {
        public static readonly SqlServerParameterBuilder Instance = new SqlServerParameterBuilder();

        /// <inheritdoc />
        public override DbProviderFactory ProviderFactory => SqlClientFactory.Instance;

        /// <inheritdoc />
        /// <remarks>变长字符串输出参数 Size 取 -1，按 NVARCHAR(MAX) 绑定，长输出不被默认长度截断。</remarks>
        protected override int DefaultVariableLengthOutputSize => -1;

        /// <inheritdoc />
        /// <remarks>二进制输出参数 Size 同取 -1，按 VARBINARY(MAX) 绑定。</remarks>
        protected override int DefaultBinaryOutputSize => -1;

        private SqlServerParameterBuilder() : base("@")
        {
        }
    }
}
