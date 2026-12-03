using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 参数构建器。
    /// <para>参数前缀为 ":"；变长字符串输出参数默认 Size 32767，bool 与 Guid 值经 NormalizeValue 转换。</para>
    /// </summary>
    internal sealed class OracleParameterBuilder : DbParameterBuilderBase
    {
        /// <summary>
        /// Oracle 参数构建器实例。
        /// </summary>
        public static readonly OracleParameterBuilder Instance = new OracleParameterBuilder();

        /// <summary>
        /// Oracle 数据库提供程序工厂。
        /// </summary>
        public override DbProviderFactory ProviderFactory => OracleClientFactory.Instance;

        /// <summary>
        /// ODP.NET 不接受 Size=-1，变长字符串输出参数默认 Size 取 32767（与 PL/SQL VARCHAR2 上限一致），
        /// 长输出不被默认长度截断；二进制参数维持基类默认（覆盖 RAW 上限）。
        /// </summary>
        protected override int DefaultVariableLengthOutputSize => 32767;

        /// <summary>
        /// 初始化 Oracle 参数构建器。Oracle 参数前缀为 ":"。
        /// </summary>
        private OracleParameterBuilder() : base(":")
        {
        }

        /// <summary>
        /// Oracle 参数值域转换，null 统一为 DBNull（bulk 数组绑定路径不经参数层的 null 转换，与其余方言原生路径的 null 行为一致），
        /// bool 转换为 decimal 的 1/0（Oracle 无原生布尔类型），Guid 转换为 16 字节数组
        /// （ODP.NET 拒绝 Guid 直接绑定，RAW(16) 列语义按字节绑定），其余值原样返回，单条与 bulk 两条写入路径共用。
        /// </summary>
        /// <param name="value">参数值。</param>
        internal static object NormalizeValue(object value)
        {
            if (value == null || value == DBNull.Value)
                return DBNull.Value;

            if (value is bool b)
                return b ? 1m : 0m;

            if (value is Guid guid)
                return guid.ToByteArray();

            return value;
        }

        /// <summary>
        /// 创建参数，bool 参数值转为 decimal 的 1/0（Oracle 无原生布尔类型）。
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数数据库类型。</param>
        /// <param name="direction">参数方向。</param>
        /// <param name="size">参数长度（字符/字节数），null 时沿用基类的输出参数默认长度策略。</param>
        public override DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
        {
            // bool → 1/0 转为 decimal（与 NUMBER 列域一致）；显式配置的 DbType.Boolean 同步剥离，
            // ODP.NET 对 Boolean DbType 映射 PL/SQL BOOLEAN，与 NUMBER 列比较时抛 ORA-00932（读路径按非零转 true 已兼容）
            value = NormalizeValue(value);
            if (dbType == DbType.Boolean)
                dbType = null;

            return base.CreateParameter(name, value, dbType, direction, size);
        }
    }
}
