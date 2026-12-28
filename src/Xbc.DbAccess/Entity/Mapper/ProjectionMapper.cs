using System.Data.Common;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 投影映射门面，供投影查询链按 <see cref="ProjectionPlan"/> 读取结果集并装配投影实例，委托构建与缓存由 <see cref="ProjectionMapperCore"/> 承担。
    /// </summary>
    internal static class ProjectionMapper
    {
        /// <summary>
        /// 读取单行并映射为投影实例，以标志位区分空结果集与「首行列值为 NULL」的映射结果（均为 default(TResult)）。
        /// </summary>
        public static async Task<(bool HasRow, TResult Value)> MapAsync<TEntity, TResult>(
            ProjectionPlan plan,
            DbDataReader reader,
            CancellationToken cancellationToken = default)
            where TEntity : class
        {
            var mapper = ProjectionMapperCore.GetOrAddProjectionMapper<TEntity, TResult>(reader, plan);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return (true, mapper(reader));

            return (false, default);
        }

        /// <summary>
        /// 读取全部数据行并映射为投影实例列表，无数据时为空列表。
        /// </summary>
        public static async Task<List<TResult>> MapListAsync<TEntity, TResult>(
            ProjectionPlan plan,
            DbDataReader reader,
            CancellationToken cancellationToken = default)
            where TEntity : class
        {
            var result = new List<TResult>();
            var mapper = ProjectionMapperCore.GetOrAddProjectionMapper<TEntity, TResult>(reader, plan);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(mapper(reader));
            }

            return result;
        }
    }
}
