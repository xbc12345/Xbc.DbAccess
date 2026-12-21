using Microsoft.Extensions.Logging.Abstractions;
using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 参数构建器基类，实现前缀规则与参数创建，输出类变长参数的默认长度由方言覆写虚属性决定。
    /// </summary>
    public abstract class DbParameterBuilderBase : IDbParameterBuilder
    {
        private readonly string parameterPrefix;

        /// <summary>
        /// 提供程序工厂。
        /// </summary>
        public abstract DbProviderFactory ProviderFactory { get; }

        /// <inheritdoc/>
        public string ParameterPrefix => parameterPrefix;

        /// <summary>
        /// 输出类方向变长字符串参数未显式指定长度时的默认 Size。
        /// </summary>
        protected virtual int DefaultVariableLengthOutputSize => 4000;

        /// <summary>
        /// 输出类方向二进制参数未显式指定长度时的默认 Size。
        /// </summary>
        protected virtual int DefaultBinaryOutputSize => 4000;

        protected DbParameterBuilderBase(string parameterPrefix)
        {
            this.parameterPrefix = parameterPrefix;
        }

        /// <inheritdoc/>
        public string GetParameterName(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));

            if (name.StartsWith(ParameterPrefix, StringComparison.Ordinal))
                return name;
            else
                return $"{ParameterPrefix}{name}";
        }

        /// <inheritdoc/>
        public virtual DbParameter CreateParameter(string name, object value, DbType? dbType = null)
        {
            return CreateParameter(name, value, dbType, ParameterDirection.Input);
        }

        /// <inheritdoc/>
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
                // 变长取方言默认值（SQL Server 为 -1 即 MAX，长输出不被截断），定长字符串没有 MAX 语义固定 4000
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

        /// <inheritdoc/>
        public virtual object NormalizeDbValue(object value) => value;
    }
}
