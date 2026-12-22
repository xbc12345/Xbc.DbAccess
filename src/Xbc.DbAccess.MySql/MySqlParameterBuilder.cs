using MySqlConnector;
using System.Data.Common;

namespace Xbc.DbAccess.MySql
{
    /// <summary>
    /// MySQL 参数构建器，参数前缀为 "@"。
    /// </summary>
    internal sealed class MySqlParameterBuilder : DbParameterBuilderBase
    {
        public static readonly MySqlParameterBuilder Instance = new MySqlParameterBuilder();

        /// <inheritdoc />
        public override DbProviderFactory ProviderFactory => MySqlConnectorFactory.Instance;

        private MySqlParameterBuilder() : base("@")
        {
        }
    }
}
