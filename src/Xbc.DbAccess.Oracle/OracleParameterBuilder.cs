using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle 参数构建器，参数前缀为 ":"。
    /// </summary>
    internal sealed class OracleParameterBuilder : DbParameterBuilderBase
    {
        public static readonly OracleParameterBuilder Instance = new OracleParameterBuilder();

        /// <inheritdoc />
        public override DbProviderFactory ProviderFactory => OracleClientFactory.Instance;

        /// <inheritdoc />
        /// <remarks>ODP.NET 不接受 Size=-1，变长字符串输出参数 Size 取 32767（与 PL/SQL VARCHAR2 上限一致），长输出不被默认长度截断。</remarks>
        protected override int DefaultVariableLengthOutputSize => 32767;

        private OracleParameterBuilder() : base(":")
        {
        }

        /// <inheritdoc />
        /// <remarks>null 统一为 DBNull，bool 转换为 decimal 的 1/0（Oracle 无原生布尔类型），Guid 转换为 16 字节数组（ODP.NET 拒绝 Guid 直接绑定，按 RAW(16) 语义字节绑定），其余值原样返回。</remarks>
        public override object NormalizeDbValue(object value)
        {
            if (value == null || value == DBNull.Value)
                return DBNull.Value;

            if (value is bool b)
                return b ? 1m : 0m;

            if (value is Guid guid)
                return guid.ToByteArray();

            return value;
        }

        /// <inheritdoc />
        /// <remarks>剥离显式 DbType.Boolean：ODP.NET 映射 PL/SQL BOOLEAN，与 NUMBER 列比较时抛 ORA-00932（读路径按非零转 true 已兼容）。</remarks>
        public override DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
        {
            if (dbType == DbType.Boolean)
                dbType = null;

            return base.CreateParameter(name, value, dbType, direction, size);
        }
    }
}
