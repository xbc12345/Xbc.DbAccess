using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 可复用命令租约，复用命令对象与参数组并按执行需要仅重绑参数值，连接与事务始终跟随当前异步调用链的上下文，
    /// 执行流程由 <see cref="DbAccess"/> 的执行核心承担，本类仅持有命令复用状态与配置规则。
    /// <para>连接由执行核心每次解析（作用域/事务内取上下文连接，独立执行时借还独立连接）并传入本类；
    /// 上下文连接与既有命令绑定的连接不同时重建命令，因此跨上下文复用租约的行为是「换连接重建」而非绑定错误。</para>
    /// </summary>
    internal sealed class ReusableCommand : IDisposable
    {
        private readonly DbAccess owner;
        private DbCommand command;
        private DbConnection commandConnection;// 创建命令时的连接（包装器）；命令的 Connection 属性指向原生内部连接，不可用于比对
        private string currentSql;
        private DbTransaction appliedTransaction;

        /// <summary>
        /// 初始化可复用命令租约。
        /// </summary>
        /// <param name="owner">所属的数据库访问实例。</param>
        internal ReusableCommand(DbAccess owner)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

#if DEBUG
        /// <summary>
        /// 当前持有的命令，仅供单元测试断言复用行为。
        /// </summary>
        internal DbCommand CommandForTest => command;
#endif

        /// <summary>
        /// 获取执行用的命令，首次调用或连接变化时在新连接上创建并复用同一命令对象（SQL 文本恒定使提供程序语句缓存命中）。
        /// <para>事务变化时重绑事务，SQL 文本变化或含非输入方向参数时全量重建参数，否则仅重绑参数值。</para>
        /// </summary>
        /// <param name="connection">执行连接（由执行核心从当前上下文解析）。</param>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="transaction">当前异步调用链上的事务。</param>
        /// <param name="parameters">参数数组。</param>
        internal DbCommand AcquireCommand(
            DbConnection connection,
            string sql,
            DbTransaction transaction,
            DbParameter[] parameters)
        {
            // 连接一致走复用路径（判定依据为创建命令时的连接：命令的 Connection 属性指向原生内部连接而非包装器，不能用于比对）；
            // 首次调用或连接变化落到尾部重建，旧命令不可复用
            if (command != null && commandConnection == connection)
            {
                // 事务变化（如进入新的嵌套事务或事务结束）：框架事务为包装器，解包出内部事务再绑定；
                // 连接已由上方保证与上下文一致，事务连接与连接恒等，绑定无需校验
                if (!ReferenceEquals(appliedTransaction, transaction))
                {
                    command.Transaction = transaction is NestedDbTransaction transactionWrapper
                        ? transactionWrapper.InnerTransaction
                        : transaction;
                    appliedTransaction = transaction;
                }

                // SQL 文本变化：更新文本并全量重建参数（逐条路径在 INSERT 与 SELECT IDENTITY、两类列集间交替；
                // 语句准备由提供程序按新文本重新执行）
                if (!string.Equals(sql, currentSql, StringComparison.Ordinal))
                {
                    command.Parameters.Clear();
                    command.CommandText = sql;

                    if (parameters != null && parameters.Length > 0)
                        command.Parameters.AddRange(parameters);

                    currentSql = sql;
                    return command;
                }

                // 参数为空时清空参数集合（如无参数的 SELECT IDENTITY 语句）
                if (parameters == null || parameters.Length == 0)
                {
                    command.Parameters.Clear();
                    return command;
                }

                // 全量重建由 NeedsParameterRebuild 判定，否则按下标仅重绑参数值（列集一致时参数顺序不变），
                // 避免参数集合重建与重新绑定的开销，是逐条批量写入的热路径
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

            // 重建命令（首次调用时命令尚不存在，DisposeCommand 对 null 无操作）；事务已由创建过程绑定，同步记录
            DbAccess.DisposeCommand(command);
            try
            {
                command = owner.CreateConfiguredCommand(connection, sql, CommandType.Text, transaction, parameters);
            }
            catch
            {
                // 重建失败时旧命令已释放，残留的已释放命令与旧连接会让后续同连接复用路径返回失效命令，
                // 清空租约状态后下次调用重新走重建路径
                Reset();
                throw;
            }

            commandConnection = connection;
            currentSql = sql;
            appliedTransaction = transaction;
            return command;
        }

        /// <summary>
        /// 判断是否需要全量重建参数集合，满足其一即重建，否则可仅重绑参数值（SQL 相同且参数非空的前提下调用）。
        /// </summary>
        /// <param name="boundParameters">命令上已绑定的参数集合。</param>
        /// <param name="parameters">调用方提交的参数数组。</param>
        private static bool NeedsParameterRebuild(System.Data.Common.DbParameterCollection boundParameters, DbParameter[] parameters)
        {
            // 数量不同直接重建，同时保证下方按索引访问 boundParameters 不越界
            if (boundParameters.Count != parameters.Length)
                return true;

            for (int i = 0; i < parameters.Length; i++)
            {
                // 含非输入方向参数（如 Oracle RETURNING INTO 输出参数）时值重绑的复制目标会成为陈旧引用，
                // 全量重建保证输出值写回调用方持有的参数对象
                if (parameters[i].Direction != ParameterDirection.Input)
                    return true;

                // 名字不一致（异构列集）按下标重绑会把值错绑进旧参数名，全量重建交由驱动判定
                if (!string.Equals(boundParameters[i].ParameterName, parameters[i].ParameterName, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 经执行核心执行非查询 SQL（命令复用由本租约承担），返回受影响的行数。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        internal Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
            => owner.ExecuteNonQueryAsync(this, sql, parameters, cancellationToken);

        /// <summary>
        /// 经执行核心执行查询 SQL（命令复用由本租约承担），返回结果集中第一行第一列的值。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        internal Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
            => owner.ExecuteScalarAsync(this, sql, parameters, cancellationToken);

        /// <summary>
        /// 释放复用的命令；连接由执行核心按执行时的上下文解析与归还，不在本类管理范围。
        /// </summary>
        public void Dispose()
        {
            // 先清空参数集合解除参数归属（AddRange 进来的调用方参数可再次提交，见 DbAccess.DisposeCommand）
            DbAccess.DisposeCommand(command);
            Reset();
        }

        /// <summary>
        /// 清空租约状态，命令/连接/事务记录一并失效；命令本身的释放由调用方先行完成，本方法不负责释放
        /// （重建失败路径旧命令已释放，Dispose 路径释放后清空）。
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
