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
        /// <param name="name">参数名。</param>
        string GetParameterName(string name);

        /// <summary>
        /// 参数值归一化，方言对特定值类型做存储形态转换，参数创建与重绑路径均须执行。
        /// </summary>
        /// <param name="value">绑定值（列转换链产物或框架托管值）。</param>
        object NormalizeDbValue(object value);

        /// <summary>
        /// 创建输入方向参数。
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数数据库类型。</param>
        DbParameter CreateParameter(string name, object value, DbType? dbType = null);

        /// <summary>
        /// 创建指定方向的参数。
        /// </summary>
        /// <param name="name">参数名。</param>
        /// <param name="value">参数值。</param>
        /// <param name="dbType">参数数据库类型。</param>
        /// <param name="direction">参数方向。</param>
        /// <param name="size">参数长度（字符/字节数）。输出类方向的变长字符串/二进制参数未指定时使用方言默认长度，定长字符串类型使用 4000。</param>
        DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null);
    }
}
