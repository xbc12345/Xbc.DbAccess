using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供 SQL 执行与参数构造的扩展方法，执行参数支持匿名对象、字典或 DbParameter 集合。
    /// </summary>
    public static class DbAccessExecuteExtensions
    {
        #region ExecuteNonQuery
        /// <summary>
        /// 执行非查询 SQL 语句，返回受影响的行数。
        /// </summary>
        public static Task<int> ExecuteNonQueryAsync(this IDbAccess dbAccess, string sql, object param = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql);
            return dbAccess.ExecuteNonQueryAsync(sql, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行非查询 SQL 语句或存储过程，返回受影响的行数。
        /// </summary>
        public static Task<int> ExecuteNonQueryAsync(this IDbAccess dbAccess, string sql, CommandType commandType, object param = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql, commandType);
            return dbAccess.ExecuteNonQueryAsync(sql, commandType, parameters, cancellationToken);
        }
        #endregion

        #region ExecuteScalar
        /// <summary>
        /// 执行查询 SQL 语句，返回结果集中的第一行第一列。
        /// </summary>
        public static Task<object> ExecuteScalarAsync(this IDbAccess dbAccess, string sql, object param = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql);
            return dbAccess.ExecuteScalarAsync(sql, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回结果集中的第一行第一列。
        /// </summary>
        public static Task<object> ExecuteScalarAsync(this IDbAccess dbAccess, string sql, CommandType commandType, object param = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql, commandType);
            return dbAccess.ExecuteScalarAsync(sql, commandType, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行查询 SQL 语句，返回结果集中的第一行第一列并转换为指定的类型。
        /// </summary>
        public static async Task<T> ExecuteScalarAsync<T>(this IDbAccess dbAccess,
            string sql,
            object param = null,
            CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql);
            object result = await dbAccess.ExecuteScalarAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
            return DbValueConvert.ChangeType<T>(result);
        }
        #endregion

        #region ExecuteReader
        /// <summary>
        /// 执行查询 SQL 语句，返回 <see cref="DbDataReader"/>。
        /// </summary>
        public static Task<DbDataReader> ExecuteReaderAsync(this IDbAccess dbAccess, string sql, object param = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql);
            return dbAccess.ExecuteReaderAsync(sql, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回 <see cref="DbDataReader"/>。
        /// </summary>
        public static Task<DbDataReader> ExecuteReaderAsync(this IDbAccess dbAccess, string sql, CommandType commandType, object param = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql, commandType);
            return dbAccess.ExecuteReaderAsync(sql, commandType, parameters, cancellationToken);
        }
        #endregion

        #region ExecuteDataSet
        /// <summary>
        /// 执行查询 SQL 语句，返回 <see cref="DataSet"/>。
        /// </summary>
        public static Task<DataSet> ExecuteDataSetAsync(this IDbAccess dbAccess, string sql, object param = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql);
            return dbAccess.ExecuteDataSetAsync(sql, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回 <see cref="DataSet"/>。
        /// </summary>
        public static Task<DataSet> ExecuteDataSetAsync(this IDbAccess dbAccess, string sql, CommandType commandType, object param = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));

            var parameters = dbAccess.ConvertToDbParameters(param, ref sql, commandType);
            return dbAccess.ExecuteDataSetAsync(sql, commandType, parameters, cancellationToken);
        }
        #endregion

        #region CreateParameters
        /// <summary>
        /// 创建参数集合。
        /// </summary>
        public static NamedDbParameterCollection NewParameters(this IDbAccess dbAccess)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            return new NamedDbParameterCollection(dbAccess.ProviderFactory.ParameterBuilder);
        }

        /// <summary>
        /// 创建参数。
        /// </summary>
        public static DbParameter CreateParameter(this IDbAccess dbAccess, string name, object value, DbType? dbType = null)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            return dbAccess.ProviderFactory.ParameterBuilder.CreateParameter(name, value, dbType);
        }

        /// <summary>
        /// 创建参数。
        /// </summary>
        public static DbParameter CreateParameter(this IDbAccess dbAccess, string name, object value, DbType? dbType, ParameterDirection direction)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            return dbAccess.ProviderFactory.ParameterBuilder.CreateParameter(name, value, dbType, direction);
        }

        /// <summary>
        /// 创建输出参数。
        /// </summary>
        public static DbParameter CreateOutputParameter(this IDbAccess dbAccess, string name, DbType? dbType, int? size = null)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            return dbAccess.ProviderFactory.ParameterBuilder.CreateParameter(name, DBNull.Value, dbType, ParameterDirection.Output, size);
        }
        #endregion
    }
}
