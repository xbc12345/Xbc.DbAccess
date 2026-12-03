using System.Data;
using System.Data.Common;
using System.Data.SQLite;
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
        public override DbProviderFactory ProviderFactory => SQLiteFactory.Instance;

        /// <summary>
        /// 初始化 SQLite 参数构建器。SQLite 参数前缀为 "@"。
        /// </summary>
        private SqliteParameterBuilder() : base("@")
        {
        }

        /// <summary>
        /// 创建参数，DateTimeOffset 参数值统一为 UTC ISO 文本（SQLite 无原生 DateTimeOffset 支持）。
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数数据库类型。</param>
        /// <param name="direction">参数方向。</param>
        /// <param name="size">参数长度（字符/字节数），null 时沿用基类的输出参数默认长度策略。</param>
        public override DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
        {
            // DateTimeOffset → UTC ISO 文本转换：TEXT 字典序即 UTC 时间序，混合偏移下范围谓词/ORDER BY/keyset 不再错序；
            // 若保留本地偏移文本，字典序由「墙上时间+偏移文本」决定，与真实时间序不符。
            // 读回 DateTimeOffset.Parse 原生支持 Z 后缀（解析为 offset=0，时刻正确，原偏移信息不保留：
            // 权衡为排序域正确优先于偏移信息保留）。显式配置的 DbType.DateTimeOffset 同步剥离，
            // System.Data.SQLite 不支持 DateTimeOffset DbType（设置即抛异常），转换后的文本按 String 绑定
            if (value is DateTimeOffset dto)
            {
                value = dto.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) + "Z";
                if (dbType == DbType.DateTimeOffset)
                    dbType = null;
            }

            return base.CreateParameter(name, value, dbType, direction, size);
        }
    }
}
