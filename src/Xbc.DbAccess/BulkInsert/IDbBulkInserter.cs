using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 原生批量插入操作接口。
    /// </summary>
    public interface IDbBulkInserter
    {
        /// <summary>
        /// 原生批量插入数据，返回受影响的行数。
        /// </summary>
        /// <param name="connection">已打开的连接。</param>
        /// <param name="transaction">事务（可选）。</param>
        /// <param name="context">批量插入操作的上下文。</param>
        /// <param name="options">批量插入操作选项。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<long> InsertAsync(
            DbConnection connection,
            DbTransaction transaction,
            BulkInsertContext context,
            BulkInsertOptions options = null,
            CancellationToken cancellationToken = default);
    }
}
