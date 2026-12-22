using Npgsql;
using System.Data.Common;

namespace Xbc.DbAccess.Npgsql
{
    /// <summary>
    /// PostgreSQL 参数构建器，参数前缀为 "@"。
    /// </summary>
    internal sealed class NpgsqlParameterBuilder : DbParameterBuilderBase
    {
        public static readonly NpgsqlParameterBuilder Instance = new NpgsqlParameterBuilder();

        /// <inheritdoc />
        public override DbProviderFactory ProviderFactory => NpgsqlFactory.Instance;

        private NpgsqlParameterBuilder() : base("@")
        {
        }
    }
}
