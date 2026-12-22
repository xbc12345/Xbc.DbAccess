using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 参数构建器，参数前缀为 "@"。
    /// </summary>
    internal sealed class SqliteParameterBuilder : DbParameterBuilderBase
    {
        public static readonly SqliteParameterBuilder Instance = new SqliteParameterBuilder();

        /// <inheritdoc />
        public override DbProviderFactory ProviderFactory => SqliteFactory.Instance;

        private SqliteParameterBuilder() : base("@")
        {
        }

        /// <inheritdoc />
        /// <remarks>DateTimeOffset 统一为 UTC ISO 文本（SQLite 无原生支持）：TEXT 字典序即 UTC 时间序，
        /// 混合偏移下范围谓词与 ORDER BY 不再错序，读回 DateTimeOffset.Parse 兼容 Z 后缀；
        /// 两驱动均不支持 DateTimeOffset 类型绑定（System.Data.SQLite 设置即抛异常，Microsoft.Data.Sqlite 按 TEXT）。</remarks>
        public override object NormalizeDbValue(object value)
        {
            return value is DateTimeOffset dto
                ? dto.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "Z"
                : value;
        }

        /// <inheritdoc />
        /// <remarks>剥离显式 DbType.DateTimeOffset，保证按文本绑定（值已在基类归一化为 UTC ISO 文本）。</remarks>
        public override DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
        {
            if (value is DateTimeOffset && dbType == DbType.DateTimeOffset)
                dbType = null;

            return base.CreateParameter(name, value, dbType, direction, size);
        }
    }
}
