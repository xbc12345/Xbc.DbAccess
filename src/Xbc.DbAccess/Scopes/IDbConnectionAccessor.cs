using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库连接访问器接口，由连接作用域与事务管理器实现，供门面统一获取当前连接。
    /// </summary>
    public interface IDbConnectionAccessor
    {
        /// <summary>
        /// 当前数据库连接，无活动连接时返回 null。
        /// </summary>
        DbConnection CurrentConnection { get; }

        /// <summary>
        /// 是否存在活动的连接。
        /// </summary>
        bool HasActiveConnection { get; }
    }
}
