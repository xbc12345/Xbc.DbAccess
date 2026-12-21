using System.Collections;
using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 参数集合，以不区分大小写的名称存储 <see cref="DbParameter"/>，支持添加、按名称取值与遍历。
    /// </summary>
    public class NamedDbParameterCollection : ICollection<DbParameter>
    {
        private readonly Dictionary<string, DbParameter> parameters
            = new Dictionary<string, DbParameter>(StringComparer.OrdinalIgnoreCase);
        private readonly IDbParameterBuilder parameterBuilder;

        /// <summary>
        /// 参数构建器。
        /// </summary>
        public IDbParameterBuilder ParameterBuilder => parameterBuilder;

        /// <inheritdoc />
        public int Count => parameters.Count;

        /// <inheritdoc />
        public bool IsReadOnly => false;

        public NamedDbParameterCollection(IDbParameterBuilder parameterBuilder)
        {
            this.parameterBuilder = parameterBuilder ?? throw new ArgumentNullException(nameof(parameterBuilder));
        }

        #region 添加参数
        /// <summary>
        /// 添加参数。
        /// </summary>
        public NamedDbParameterCollection Add(string name, object value, DbType? dbType = null)
        {
            var parameter = parameterBuilder.CreateParameter(name, value, dbType);
            parameters.Add(parameter.ParameterName, parameter);
            return this;
        }

        /// <summary>
        /// 添加输出参数。
        /// </summary>
        public NamedDbParameterCollection AddOutput(string name, DbType dbType, int? size = null)
        {
            var parameter = parameterBuilder.CreateParameter(name, DBNull.Value, dbType, ParameterDirection.Output, size);
            parameters.Add(parameter.ParameterName, parameter);
            return this;
        }

        /// <summary>
        /// 添加返回值参数。
        /// </summary>
        public NamedDbParameterCollection AddReturnValue(string name, DbType dbType)
        {
            var parameter = parameterBuilder.CreateParameter(name, DBNull.Value, dbType, ParameterDirection.ReturnValue);
            parameters.Add(parameter.ParameterName, parameter);
            return this;
        }

        /// <summary>
        /// 添加参数。
        /// </summary>
        public NamedDbParameterCollection Add(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
        {
            var parameter = parameterBuilder.CreateParameter(name, value, dbType, direction, size);
            parameters.Add(parameter.ParameterName, parameter);
            return this;
        }
        #endregion

        #region 获取参数值
        /// <summary>
        /// 获取指定名称的参数值，参数不存在时抛出异常。
        /// </summary>
        public object this[string name] => GetValue(name);

        /// <summary>
        /// 获取指定名称的参数值。
        /// </summary>
        public object GetValue(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));

            var parameterName = parameterBuilder.GetParameterName(name);
            if (!parameters.TryGetValue(parameterName, out var param))
                throw new ArgumentException($"参数集合中不存在指定参数: '{parameterName}'。", nameof(name));

            return param.Value;
        }

        /// <summary>
        /// 获取指定名称的参数值并经 <see cref="DbValueConvert"/> 转换为指定类型，转换失败抛出异常。
        /// </summary>
        public T GetValue<T>(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));

            var parameterName = parameterBuilder.GetParameterName(name);
            if (!parameters.TryGetValue(parameterName, out var param))
                throw new ArgumentException($"参数集合中不存在指定参数: '{parameterName}'。", nameof(name));

            return DbValueConvert.ChangeType<T>(param.Value);
        }

        /// <summary>
        /// 获取指定名称的参数值，参数时存在返回 true，不存在返回 false。
        /// </summary>
        public bool TryGetValue(string name, out object value)
        {
            value = DBNull.Value;

            if (string.IsNullOrEmpty(name))
                return false;

            var parameterName = parameterBuilder.GetParameterName(name);
            if (!parameters.TryGetValue(parameterName, out var param))
                return false;

            value = param.Value;
            return true;
        }

        /// <summary>
        /// 获取指定名称的参数值并经 <see cref="DbValueConvert"/> 转换为指定类型，参数存在且转换成功时返回 true，否则返回 false。
        /// </summary>
        public bool TryGetValue<T>(string name, out T value)
        {
            value = default;

            if (string.IsNullOrEmpty(name))
                return false;

            var parameterName = parameterBuilder.GetParameterName(name);
            if (!parameters.TryGetValue(parameterName, out var param))
                return false;

            try
            {
                value = DbValueConvert.ChangeType<T>(param.Value);
                return true;
            }
            catch
            {
                return false;
            }
        }
        #endregion

        #region ICollection<DbParameter> 实现
        /// <inheritdoc />
        public void Add(DbParameter parameter)
        {
            Guard.ThrowIfNull(parameter, nameof(parameter));
            parameters.Add(parameterBuilder.GetParameterName(parameter.ParameterName), parameter);
        }

        /// <inheritdoc />
        public void Clear()
        {
            parameters.Clear();
        }

        /// <inheritdoc />
        public bool Contains(DbParameter parameter)
        {
            Guard.ThrowIfNull(parameter, nameof(parameter));
            return parameters.ContainsKey(parameterBuilder.GetParameterName(parameter.ParameterName));
        }

        /// <summary>
        /// 确定集合是否包含指定名称的参数。
        /// </summary>
        public bool Contains(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));

            var parameterName = parameterBuilder.GetParameterName(name);
            return parameters.ContainsKey(parameterName);
        }

        /// <inheritdoc />
        public void CopyTo(DbParameter[] array, int arrayIndex)
        {
            parameters.Values.CopyTo(array, arrayIndex);
        }

        /// <inheritdoc />
        public bool Remove(DbParameter parameter)
        {
            Guard.ThrowIfNull(parameter, nameof(parameter));
            return parameters.Remove(parameterBuilder.GetParameterName(parameter.ParameterName));
        }

        /// <summary>
        /// 从集合中移除指定名称的参数。
        /// </summary>
        public bool Remove(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));

            var parameterName = parameterBuilder.GetParameterName(name);
            return parameters.Remove(parameterName);
        }

        /// <inheritdoc />
        public IEnumerator<DbParameter> GetEnumerator()
        {
            return parameters.Values.GetEnumerator();
        }

        /// <inheritdoc />
        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
        #endregion
    }
}
