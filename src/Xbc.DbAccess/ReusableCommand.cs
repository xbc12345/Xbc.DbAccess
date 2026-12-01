using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 可复用命令租约，在同一连接作用域/事务内反复执行时复用连接与命令，执行流程由 <see cref="DbAccess"/> 的执行核心承担，本类仅持有复用状态与命令配置规则。
    /// <para>连接释放职责在首次执行时记录，独立获取的连接由租约释放时归还连接管理器，作用域/事务内的连接由对应管理器释放。</para>
    /// </summary>
    internal sealed class ReusableCommand : IDisposable
    {
        private readonly DbAccess owner;
        private DbConnection connection;
        private DbCommand command;
        private string currentSql;
        private DbTransaction appliedTransaction;
        private bool manageConnection;// 本租约是否负责管理连接释放，首次执行时记录

        /// <summary>
        /// 初始化可复用命令租约。
        /// </summary>
        /// <param name="owner">所属的数据库访问实例。</param>
        internal ReusableCommand(DbAccess owner)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        }

        /// <summary>
        /// 所属的数据库访问实例。
        /// </summary>
        internal DbAccess Owner => owner;

        /// <summary>
        /// 当前解析的数据库连接：首次执行由执行核心解析并经 <see cref="Configure"/> 记录，此后在同一作用域内复用。
        /// </summary>
        internal DbConnection Connection => connection;

        /// <summary>
        /// 按执行需要配置租约。首次执行时创建（含提供程序级配置）。
        /// <para>此后 SQL 文本变化或含非输入方向参数（如 Oracle RETURNING INTO 输出参数，须全量重建以保证输出值写回调用方持有的参数对象）
        /// 时全量重建参数，事务变化时同步命令绑定的事务。</para>
        /// <para>SQL 文本不变且参数名一致、全为输入方向时仅重绑参数值。</para>
        /// </summary>
        /// <param name="connection">数据库连接（由执行核心解析）。</param>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="transaction">当前异步调用链上的事务。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="manageConnection">本租约是否负责管理连接释放（独立获取的连接，无作用域/事务上下文时解析所得），仅首次执行记录。</param>
        internal DbCommand Configure(
            DbConnection connection,
            string sql,
            DbTransaction transaction,
            DbParameter[] parameters,
            bool manageConnection)
        {
            this.connection = connection;

            // 首次执行：创建命令（含提供程序级配置，如 Oracle 的 BindByName），记录当前 SQL、事务与连接释放职责
            if (command == null)
            {
                command = owner.CreateConfiguredCommand(connection, sql, CommandType.Text, transaction, parameters);
                currentSql = sql;
                appliedTransaction = transaction;
                this.manageConnection = manageConnection;
                return command;
            }

            // 事务变化（如进入新的嵌套事务）：同步命令绑定的事务（框架事务为包装器，解包后绑定）
            if (!ReferenceEquals(appliedTransaction, transaction))
            {
                command.Transaction = transaction is NestedDbTransaction transactionWrapper
                    ? transactionWrapper.InnerTransaction
                    : transaction;
                appliedTransaction = transaction;
            }

            // SQL 文本变化（如逐条路径在 INSERT 与 SELECT IDENTITY、两类列集间交替）：
            // 更新命令文本并全量重建参数（语句准备由提供程序按新文本重新执行）
            if (!string.Equals(sql, currentSql, StringComparison.Ordinal))
            {
                command.Parameters.Clear();
                command.CommandText = sql;

                if (parameters != null && parameters.Length > 0)
                    command.Parameters.AddRange(parameters);

                currentSql = sql;
                return command;
            }

            // 参数为空：清空参数集合（如无参数的 SELECT IDENTITY 语句）
            if (parameters == null || parameters.Length == 0)
            {
                command.Parameters.Clear();
                return command;
            }

            // 含非输入方向参数、参数数量变化或参数名与既有命令不一致时全量重建参数集合，否则走值重绑热路径
            if (NeedsParameterRebuild(command.Parameters, parameters))
            {
                command.Parameters.Clear();
                command.Parameters.AddRange(parameters);
                return command;
            }

            // SQL 文本相同且参数名一致、全为输入方向（列集一致，参数顺序不变）：仅重绑参数值，
            // 避免参数集合重建与重新绑定的开销（逐条批量插入的热路径）
            for (int i = 0; i < parameters.Length; i++)
            {
                command.Parameters[i].Value = parameters[i].Value;
            }

            return command;
        }

        /// <summary>
        /// 判断是否需要全量重建参数集合，满足其一即重建，否则可仅重绑参数值（SQL 相同且参数非空的前提下调用）。
        /// </summary>
        /// <param name="boundParameters">命令上已绑定的参数集合。</param>
        /// <param name="parameters">调用方提交的参数数组。</param>
        private static bool NeedsParameterRebuild(System.Data.Common.DbParameterCollection boundParameters, DbParameter[] parameters)
        {
            // 含非输入方向参数（如 Oracle RETURNING INTO 输出参数）：值重绑的复制目标会成为陈旧引用，
            // 全量重建保证输出值写回调用方持有的参数对象
            if (parameters.Any(parameter => parameter.Direction != ParameterDirection.Input))
                return true;

            // 参数数量变化
            if (boundParameters.Count != parameters.Length)
                return true;

            // 同数量的异构列集，按下标重绑会把值错绑进旧参数名，全量重建交由驱动判定
            for (int i = 0; i < parameters.Length; i++)
            {
                if (!string.Equals(boundParameters[i].ParameterName, parameters[i].ParameterName, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 释放复用的命令，独立获取的连接归还连接管理器，作用域/事务内的连接由对应管理器释放。
        /// </summary>
        public void Dispose()
        {
            // 先清空参数集合解除参数归属（AddRange 进来的调用方参数可再次提交，见 DbAccess.DisposeCommand）
            DbAccess.DisposeCommand(command);
            command = null;
            currentSql = null;

            if (connection != null)
            {
                // 释放职责按首次执行时刻判定，与释放时所处的异步上下文无关；
                // 经连接管理器归还而非直接 Dispose，非池化时断裂连接的释放异常由管理器吞掉记日志
                if (manageConnection)
                    owner.Factory.ConnectionManager.Release(connection);

                connection = null;
            }
        }
    }
}
