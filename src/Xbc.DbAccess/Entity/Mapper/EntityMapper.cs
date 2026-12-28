using System.Data.Common;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体映射门面，泛型入口（编译期类型）与运行期类型入口（导航装配、多结果集）共用同一编译委托，非泛型形态经委托协变强转复用。
    /// </summary>
    internal static class EntityMapper
    {
        /// <summary>
        /// 读取单条数据并映射为类型 <typeparamref name="T"/> 的实例，未读取到数据时为 null。
        /// </summary>
        public static async Task<T> MapAsync<T>(DbDataReader reader, CancellationToken cancellationToken = default) where T : class
        {
            var mapper = (Func<DbDataReader, T>)EntityMapperCore.GetOrAddMapper(typeof(T), reader);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return mapper(reader);

            return null;
        }

        /// <summary>
        /// 读取全部数据并映射为类型 <typeparamref name="T"/> 的实例列表，无数据时为空列表。
        /// </summary>
        public static async Task<List<T>> MapListAsync<T>(DbDataReader reader, CancellationToken cancellationToken = default) where T : class
        {
            var result = new List<T>();
            var mapper = (Func<DbDataReader, T>)EntityMapperCore.GetOrAddMapper(typeof(T), reader);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(mapper(reader));
            }

            return result;
        }

        /// <summary>
        /// 读取单条数据并映射为指定实体类型的实例（实体类型运行期确定时的入口），未读取到数据时为 null。
        /// </summary>
        public static async Task<object> MapAsync(Type entityType, DbDataReader reader, CancellationToken cancellationToken = default)
        {
            var mapper = (Func<DbDataReader, object>)EntityMapperCore.GetOrAddMapper(entityType, reader);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return mapper(reader);

            return null;
        }

        /// <summary>
        /// 读取全部数据并映射为指定实体类型的实例列表（实体类型运行期确定时的入口），无数据时为空列表。
        /// </summary>
        public static async Task<List<object>> MapListAsync(Type entityType, DbDataReader reader, CancellationToken cancellationToken = default)
        {
            var result = new List<object>();
            var mapper = (Func<DbDataReader, object>)EntityMapperCore.GetOrAddMapper(entityType, reader);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(mapper(reader));
            }

            return result;
        }
    }
}
