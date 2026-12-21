using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 参数构建器接口，负责创建参数，并将参数名规范为带前缀的形式。
    /// </summary>
    public interface IDbParameterBuilder
    {
        /// <summary>
        /// 参数前缀。
        /// </summary>
        string ParameterPrefix { get; }

        /// <summary>
        /// 获取带前缀的参数名，已带前缀时原样返回。
        /// </summary>
        string GetParameterName(string name);

        /// <summary>
        /// 参数值归一化，方言对特定值类型做存储形态转换。
        /// </summary>
        object NormalizeDbValue(object value);

        /// <summary>
        /// 创建输入方向参数。
        /// </summary>
        DbParameter CreateParameter(string name, object value, DbType? dbType = null);

        /// <summary>
        /// 创建指定方向的参数。
        /// </summary>
        DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null);
    }
}
