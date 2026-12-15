using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite 参数构建器。
    /// <para>参数前缀为 "@"；DateTimeOffset 参数值统一转换为 UTC ISO 文本。</para>
    /// </summary>
    internal sealed class SqliteParameterBuilder : DbParameterBuilderBase
    {
        /// <summary>
        /// SQLite 参数构建器实例。
        /// </summary>
        public static readonly SqliteParameterBuilder Instance = new SqliteParameterBuilder();

        /// <summary>
        /// SQLite 数据库提供程序工厂。
        /// </summary>
        public override DbProviderFactory ProviderFactory => SqliteFactory.Instance;

        /// <summary>
        /// 初始化 SQLite 参数构建器。SQLite 参数前缀为 "@"。
        /// </summary>
        private SqliteParameterBuilder() : base("@")
        {
        }

        /// <summary>
        /// 参数值归一化，DateTimeOffset 统一为 UTC ISO 文本（SQLite 无原生 DateTimeOffset 支持）。
        /// </summary>
        public override object NormalizeDbValue(object value)
        {
            // DateTimeOffset → UTC ISO 文本：TEXT 字典序即 UTC 时间序，混合偏移下范围谓词/ORDER BY 不再错序；
            // 读回 DateTimeOffset.Parse 原生兼容 Z 后缀。两驱动均不支持 DateTimeOffset 类型绑定
            // （System.Data.SQLite 设置即抛异常，Microsoft.Data.Sqlite 按 TEXT）
            return value is DateTimeOffset dto
                ? dto.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "Z"
                : value;
        }

        /// <summary>
        /// 创建参数，剥离显式 DbType.DateTimeOffset 统一按文本绑定（值已在基类归一化为 UTC ISO 文本）。
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数数据库类型。</param>
        /// <param name="direction">参数方向。</param>
        /// <param name="size">参数长度（字符/字节数），null 时沿用基类的输出参数默认长度策略。</param>
        public override DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
        {
            // DateTimeOffset 已由基类统一归一化为 UTC 文本，此处剥离显式 DbType 保证按文本绑定
            if (value is DateTimeOffset && dbType == DbType.DateTimeOffset)
                dbType = null;

            return base.CreateParameter(name, value, dbType, direction, size);
        }
    }
}
