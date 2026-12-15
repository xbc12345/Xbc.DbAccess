using Microsoft.Extensions.Logging.Abstractions;
using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 参数构建器基类，负责创建带前缀的参数，并为输出类方向的变长字符串与二进制参数提供方言默认长度。
    /// </summary>
    public abstract class DbParameterBuilderBase : IDbParameterBuilder
    {
        private readonly string parameterPrefix;

        /// <summary>
        /// 提供程序工厂。
        /// </summary>
        public abstract DbProviderFactory ProviderFactory { get; }

        /// <summary>
        /// 参数前缀。
        /// </summary>
        public string ParameterPrefix => parameterPrefix;

        /// <summary>
        /// 输出类方向变长字符串参数（String、AnsiString）未显式指定长度时的默认 Size，基类为跨库安全的 4000，
        /// SQL Server 覆写为 -1（MAX），Oracle 覆写为 32767（PL/SQL VARCHAR2 上限，ODP.NET 不接受 -1）。
        /// </summary>
        protected virtual int DefaultVariableLengthOutputSize => 4000;

        /// <summary>
        /// 输出类方向二进制参数（Binary）未显式指定长度时的默认 Size，
        /// 基类为覆盖 RAW 上限的 4000，SQL Server 覆写为 -1（VARBINARY(MAX)）。
        /// </summary>
        protected virtual int DefaultBinaryOutputSize => 4000;

        /// <summary>
        /// 初始化参数构建器基类。
        /// </summary>
        /// <param name="parameterPrefix">参数前缀。</param>
        protected DbParameterBuilderBase(string parameterPrefix)
        {
            Guard.ThrowIfNull(parameterPrefix, nameof(parameterPrefix));
            this.parameterPrefix = parameterPrefix;
        }

        /// <summary>
        /// 获取带前缀的参数名。
        /// </summary>
        /// <param name="name">参数名。</param>
        public string GetParameterName(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));

            if (name.StartsWith(ParameterPrefix, StringComparison.Ordinal))
                return name;
            else
                return $"{ParameterPrefix}{name}";
        }

        /// <summary>
        /// 创建输入方向参数。
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数数据库类型。</param>
        public virtual DbParameter CreateParameter(string name, object value, DbType? dbType = null)
        {
            return CreateParameter(name, value, dbType, ParameterDirection.Input);
        }

        /// <summary>
        /// 创建指定方向的参数，参数值经 <see cref="NormalizeDbValue"/> 归一化后绑定。
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数数据库类型。</param>
        /// <param name="direction">参数方向。</param>
        /// <param name="size">参数长度（字符/字节数），null 时对输出类方向的变长字符串/二进制参数使用方言默认长度，定长字符串类型使用 4000。</param>
        public virtual DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
        {
            var parameterName = GetParameterName(name);
            var parameter = ProviderFactory.CreateParameter();
            parameter.Direction = direction;
            parameter.ParameterName = parameterName;
            parameter.Value = value == null || value == DBNull.Value
                ? DBNull.Value
                : NormalizeDbValue(value);

            if (dbType.HasValue)
                parameter.DbType = dbType.Value;

            if (size.HasValue)
            {
                // 调用方显式指定的长度（如超长字符串或二进制输出参数），不再应用默认值
                parameter.Size = size.Value;
            }
            else if (direction != ParameterDirection.Input && parameter.Size == 0)
            {
                // 输出类方向的字符串/二进制参数无法从值推导长度，SQL Server 与 Oracle 拒绝 Size=0，必须给默认长度；
                // 变长字符串与二进制取方言默认值（SQL Server 为 -1 即 MAX 绑定，Oracle 字符串为 32767），
                // 长输出不被默认长度静默截断；定长字符串没有 MAX 语义固定 4000
                var effectiveDbType = parameter.DbType;
                if (effectiveDbType == DbType.String || effectiveDbType == DbType.AnsiString)
                    parameter.Size = DefaultVariableLengthOutputSize;
                else if (effectiveDbType == DbType.Binary)
                    parameter.Size = DefaultBinaryOutputSize;
                else if (effectiveDbType == DbType.StringFixedLength || effectiveDbType == DbType.AnsiStringFixedLength)
                    parameter.Size = 4000;
            }

            return parameter;
        }

        /// <summary>
        /// 参数值归一化，方言对特定值类型做存储形态转换，参数创建与重绑路径均须执行。
        /// </summary>
        /// <param name="value">绑定值（列转换链产物或框架托管值）。</param>
        public virtual object NormalizeDbValue(object value) => value;
    }
}
