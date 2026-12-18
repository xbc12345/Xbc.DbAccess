using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 可复用命令租约，重复执行 SQL 时复用命令对象与参数组，仅重绑参数值。
    /// <para>连接与事务跟随当前执行上下文，命令复用仅限同一上下文内，跨上下文复用租约时命令按新连接重建。</para>
    /// </summary>
    public sealed class ReusableCommand : DisposableBase
    {
        private readonly DbAccess owner;
        private DbCommand command;
        private DbConnection commandConnection;// 创建命令时的连接（包装器）；命令的 Connection 属性指向原生内部连接，不可用于比对
        private string currentSql;
        private DbTransaction appliedTransaction;

        internal ReusableCommand(DbAccess owner)
        {
            this.owner = owner;
        }

#if DEBUG
        /// <summary>
        /// 当前持有的命令，仅供单元测试断言复用行为。
        /// </summary>
        internal DbCommand CommandForTest => command;
#endif

        /// <summary>
        /// 获取执行用的命令，首次调用或连接变化时重建命令，同上下文内复用并按需重绑。
        /// <para>事务变化时重绑事务，SQL 文本变化或含非输入方向参数时全量重建参数，否则仅重绑参数值。</para>
        /// </summary>
        internal DbCommand AcquireCommand(DbConnection connection, string sql, DbTransaction transaction, DbParameter[] parameters)
        {
            ThrowIfDisposed();

            // 首次调用或连接变化：先释放旧命令（参数归属解除后调用方数组可再次提交），再重建
            if (command == null || commandConnection != connection)
            {
                if (command != null)
                {
                    command.Parameters.Clear();
                    command.Dispose();
                }

                try
                {
                    command = owner.CreateConfiguredCommand(connection, sql, CommandType.Text, transaction, parameters);
                }
                catch
                {
                    // 重建失败时旧命令已释放，不重置则残留的已释放命令与旧连接会让后续同连接复用路径返回失效命令
                    Reset();
                    throw;
                }

                commandConnection = connection;
                currentSql = sql;
                appliedTransaction = transaction;
                return command;
            }

            // 事务变化（如进入新的嵌套事务或事务结束）时重绑；连接已与上下文一致，无需校验事务归属
            if (!ReferenceEquals(appliedTransaction, transaction))
            {
                command.Transaction = transaction is NestedDbTransaction transactionWrapper
                    ? transactionWrapper.InnerTransaction
                    : transaction;
                appliedTransaction = transaction;
            }

            // SQL 文本变化
            if (!string.Equals(sql, currentSql, StringComparison.Ordinal))
            {
                command.CommandText = sql;
                command.Parameters.Clear();

                if (parameters != null && parameters.Length > 0)
                    command.Parameters.AddRange(parameters);

                currentSql = sql;
                return command;
            }

            // 参数为空时清空参数集合
            if (parameters == null || parameters.Length == 0)
            {
                command.Parameters.Clear();
                return command;
            }

            if (NeedsParameterRebuild(command.Parameters, parameters))
            {
                command.Parameters.Clear();
                command.Parameters.AddRange(parameters);
                return command;
            }

            for (int i = 0; i < parameters.Length; i++)
            {
                command.Parameters[i].Value = parameters[i].Value;
            }

            return command;
        }

        /// <summary>
        /// 判定调用方可仅重绑参数值（false）或须全量重建参数集合（true）。
        /// </summary>
        private static bool NeedsParameterRebuild(System.Data.Common.DbParameterCollection boundParameters, DbParameter[] parameters)
        {
            if (boundParameters.Count != parameters.Length)
                return true;

            for (int i = 0; i < parameters.Length; i++)
            {
                // 含非输入方向参数（如 Oracle RETURNING INTO 输出参数）时输出值会写进旧参数对象，须重建换上调用方持有的新对象
                if (parameters[i].Direction != ParameterDirection.Input)
                    return true;

                // 名字不一致时按下标重绑会把值错绑进旧参数名，须全量重建
                if (!string.Equals(boundParameters[i].ParameterName, parameters[i].ParameterName, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 经可复用命令租约执行非查询 SQL，返回受影响的行数。
        /// </summary>
        public Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
            => owner.ExecuteNonQueryAsync(this, sql, parameters, cancellationToken);

        /// <summary>
        /// 经可复用命令租约执行查询 SQL，返回结果集中的第一行第一列。
        /// </summary>
        public Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
            => owner.ExecuteScalarAsync(this, sql, parameters, cancellationToken);

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (command != null)
            {
                command.Parameters.Clear();
                command.Dispose();
            }

            Reset();
        }

        /// <summary>
        /// 清空租约状态引用。
        /// </summary>
        private void Reset()
        {
            command = null;
            commandConnection = null;
            currentSql = null;
            appliedTransaction = null;
        }
    }
}
