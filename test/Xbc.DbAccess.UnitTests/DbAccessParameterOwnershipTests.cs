using System.Data;
using System.Data.Common;
using Xbc.DbAccess.Sqlite;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 共享带归属校验模拟管道（静态注入钩子）的测试集合：集合内测试类串行执行，
    /// 避免并行测试类改写 ThrowOnConfigure 等共享静态导致互相误伤。
    /// </summary>
    [CollectionDefinition("OwnershipFakePipeline")]
    public class OwnershipFakePipelineCollection
    {
    }

    /// <summary>
    /// 一次性执行的命令失败路径测试：装配失败、DataSet 填充失败与读取器命令释放失败时，
    /// 命令须释放且参数归属解除（连接不因命令释放失败而泄漏），调用方参数数组可再次提交。
    /// <para>参数跨集合提交会被部分真实驱动拒绝（SqlClient），SQLite 不校验归属，
    /// 契约行为以带归属校验的模拟管道复现；失败经 ConfigureCommand 覆写、参数添加、
    /// 适配器 Fill 与命令 Dispose 四个注入点触发。</para>
    /// </summary>
    [Collection("OwnershipFakePipeline")]
    public class DbAccessParameterOwnershipTests : IDisposable
    {
        private const string InsertSql = "INSERT INTO t (c0, c1) VALUES (@p_0, @p_1)";

        // 工厂启用统计即注册进全局注册表，测试结束后须注销，避免污染仪表测试的串行阶段
        private readonly List<OwnershipFakeDbAccessFactory> createdFactories = new List<OwnershipFakeDbAccessFactory>();

        private IDbAccess CreateDbAccess()
        {
            var factory = new OwnershipFakeDbAccessFactory();
            createdFactories.Add(factory);
            return factory.Create();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            foreach (var factory in createdFactories)
                (factory as IDisposable)?.Dispose();

            createdFactories.Clear();
        }

        private static DbParameter[] CreateParameters(IDbAccess dbAccess)
        {
            var builder = dbAccess.ProviderFactory.ParameterBuilder;
            return new[]
            {
                builder.CreateParameter("p_0", 1),
                builder.CreateParameter("p_1", 2)
            };
        }

        [Fact]
        public async Task ExecuteNonQuery_命令装配失败_参数归属解除_可再次提交()
        {
            using var dbAccess = CreateDbAccess();
            var parameters = CreateParameters(dbAccess);

            OwnershipFakeProviderFactory.ThrowOnConfigure = true;
            try
            {
                var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                    dbAccess.ExecuteNonQueryAsync(InsertSql, parameters));
                Assert.IsType<InvalidOperationException>(exception);
            }
            finally
            {
                OwnershipFakeProviderFactory.ThrowOnConfigure = false;
            }

            var rowsAffected = await dbAccess.ExecuteNonQueryAsync(InsertSql, parameters);
            Assert.Equal(0, rowsAffected);
        }

        [Fact]
        public async Task ExecuteScalar_命令装配失败_参数归属解除_可再次提交()
        {
            using var dbAccess = CreateDbAccess();
            var parameters = CreateParameters(dbAccess);

            OwnershipFakeProviderFactory.ThrowOnConfigure = true;
            try
            {
                var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                    dbAccess.ExecuteScalarAsync(InsertSql, parameters));
                Assert.IsType<InvalidOperationException>(exception);
            }
            finally
            {
                OwnershipFakeProviderFactory.ThrowOnConfigure = false;
            }

            var rowsAffected = await dbAccess.ExecuteNonQueryAsync(InsertSql, parameters);
            Assert.Equal(0, rowsAffected);
        }

        [Fact]
        public async Task ExecuteReader_命令装配失败_参数归属解除_可再次提交()
        {
            using var dbAccess = CreateDbAccess();
            var parameters = CreateParameters(dbAccess);

            OwnershipFakeProviderFactory.ThrowOnConfigure = true;
            try
            {
                var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                    dbAccess.ExecuteReaderAsync(InsertSql, parameters));
                Assert.IsType<InvalidOperationException>(exception);
            }
            finally
            {
                OwnershipFakeProviderFactory.ThrowOnConfigure = false;
            }

            var rowsAffected = await dbAccess.ExecuteNonQueryAsync(InsertSql, parameters);
            Assert.Equal(0, rowsAffected);
        }

        [Fact]
        public async Task ExecuteDataSet_命令装配失败_参数归属解除_可再次提交()
        {
            using var dbAccess = CreateDbAccess();
            var parameters = CreateParameters(dbAccess);

            OwnershipFakeProviderFactory.ThrowOnConfigure = true;
            try
            {
                var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                    dbAccess.ExecuteDataSetAsync(InsertSql, parameters));
                Assert.IsType<InvalidOperationException>(exception);
            }
            finally
            {
                OwnershipFakeProviderFactory.ThrowOnConfigure = false;
            }

            var rowsAffected = await dbAccess.ExecuteNonQueryAsync(InsertSql, parameters);
            Assert.Equal(0, rowsAffected);
        }

        [Fact]
        public async Task ExecuteNonQuery_参数添加中途失败_参数归属解除_可再次提交()
        {
            using var dbAccess = CreateDbAccess();
            var parameters = CreateParameters(dbAccess);

            // 第二个参数触发添加失败，此前已加入集合的参数归属卡在未释放的命令上（对齐 SqlClient 的部分加入语义）
            OwnershipFakeDbParameterCollection.ThrowOnParameterName = "@p_1";
            try
            {
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    dbAccess.ExecuteNonQueryAsync(InsertSql, parameters));
            }
            finally
            {
                OwnershipFakeDbParameterCollection.ThrowOnParameterName = null;
            }

            var rowsAffected = await dbAccess.ExecuteNonQueryAsync(InsertSql, parameters);
            Assert.Equal(0, rowsAffected);
        }

        [Fact]
        public async Task ExecuteDataSet_Fill失败_参数归属解除_可再次提交()
        {
            using var dbAccess = CreateDbAccess();
            var parameters = CreateParameters(dbAccess);

            // 命令装配成功后适配器 Fill 失败：失败路径同样须解除参数归属（此前仅成功路径显式 Clear）
            OwnershipFakeDbDataAdapter.FillException = new InvalidOperationException("模拟 Fill 失败。");
            try
            {
                var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                    dbAccess.ExecuteDataSetAsync(InsertSql, parameters));
                Assert.IsType<InvalidOperationException>(exception);
            }
            finally
            {
                OwnershipFakeDbDataAdapter.FillException = null;
            }

            var rowsAffected = await dbAccess.ExecuteNonQueryAsync(InsertSql, parameters);
            Assert.Equal(0, rowsAffected);
        }

        [Fact]
        public async Task ReusableCommand_重建失败_租约状态重置_可继续执行()
        {
            var factory = new OwnershipFakeDbAccessFactory();
            createdFactories.Add(factory);
            using var dbAccess = (DbAccess)factory.Create();
            var parameters = CreateParameters(dbAccess);
            var lease = dbAccess.CreateReusableCommand();

            // 事务内租约首建命令（绑定事务连接）
            DbCommand firstCommand;
            using (var transaction = await dbAccess.BeginTransactionAsync())
            {
                await dbAccess.ExecuteNonQueryAsync(lease, InsertSql, parameters);
                firstCommand = lease.CommandForTest;
                Assert.NotNull(firstCommand);
                transaction.Commit();
            }

            // 无上下文执行：借到新连接触发重建，注入命令装配失败
            OwnershipFakeProviderFactory.ThrowOnConfigure = true;
            try
            {
                var exception = await Assert.ThrowsAnyAsync<Exception>(() =>
                    dbAccess.ExecuteNonQueryAsync(lease, InsertSql, parameters));
                Assert.IsType<InvalidOperationException>(exception);

                // 修复契约：重建失败后租约不得残留已释放命令，下次调用重新走重建路径
                Assert.Null(lease.CommandForTest);
            }
            finally
            {
                OwnershipFakeProviderFactory.ThrowOnConfigure = false;
            }

            // 新事务（新连接）继续执行：重建成功且参数数组可再次提交
            using (var transaction = await dbAccess.BeginTransactionAsync())
            {
                await dbAccess.ExecuteNonQueryAsync(lease, InsertSql, parameters);
                Assert.NotSame(firstCommand, lease.CommandForTest);
            }
        }

        [Fact]
        public async Task ExecuteReader_命令释放失败_连接仍归还()
        {
            var factory = new OwnershipFakeDbAccessFactory();
            createdFactories.Add(factory);
            using var dbAccess = (DbAccess)factory.Create();
            var parameters = CreateParameters(dbAccess);

            var reader = await dbAccess.ExecuteReaderAsync("SELECT * FROM t", parameters);
            OwnershipFakeDbCommand.ThrowOnDispose = true;
            try
            {
                // 修复契约：命令释放失败不得跳过连接归还（修复前 reader.Dispose 抛出且独立借出的连接泄漏）
                var exception = Record.Exception(() => reader.Dispose());
                Assert.Null(exception);
            }
            finally
            {
                OwnershipFakeDbCommand.ThrowOnDispose = false;
            }

            Assert.Equal(0, factory.ConnectionManager.GetStatistics().ActiveConnections);
        }

        public static TheoryData<object> ScalarCarriers => new TheoryData<object>
        {
            "误传字符串", 100, 3.14, true, 123.45m,
            new DateTime(2024, 1, 15), new DateTimeOffset(2024, 1, 15, 8, 0, 0, TimeSpan.Zero),
            TimeSpan.FromMinutes(5), Guid.NewGuid(),
            new byte[] { 1, 2, 3 }, (int?)42, SampleDirection.Input,
            new SamplePoint(1, 2), (Id: 7, Name: "x")
        };

        [Theory]
        [MemberData(nameof(ScalarCarriers))]
        public void ConvertToDbParameters_基础标量参数_抛出明确异常(object param)
        {
            using var dbAccess = CreateDbAccess();
            var sql = "SELECT 1";

            // 基础标量（值类型/string/数组）的反射属性枚举要么为空产出空参数（param 被静默忽略），
            // 要么枚举出 Year/Item1 等语义无关成员，分发链尾部拦截为明确报错
            var exception = Assert.Throws<ArgumentException>(() =>
                dbAccess.ConvertToDbParameters(param, ref sql));

            Assert.Contains("不支持基础类型", exception.Message);
        }

        private enum SampleDirection
        {
            Input
        }

        private readonly record struct SamplePoint(int X, int Y);
    }

    #region 带归属校验的模拟管道

    /// <summary>
    /// 模拟数据库访问工厂：模拟 ADO 管道 + 真实 SQLite 方言（执行核心仅用方言的参数上限与保存点约定）。
    /// </summary>
    internal sealed class OwnershipFakeDbAccessFactory : DbAccessFactoryBase
    {
        public OwnershipFakeDbAccessFactory()
            : base(new DbConnectionOptions
            {
                ConnectionString = "Data Source=ownership-fake",
                EnableStatistics = true,// 读取器测试断言 ActiveConnections 归还，须启用统计
                PoolOptions = { Enabled = false }
            })
        {
        }

        public override DbAccessProviderFactory ProviderFactory => OwnershipFakeProviderFactory.Instance;
    }

    /// <summary>
    /// 模拟提供程序工厂：ConfigureCommand 可注入装配失败（触发命令构造后、返回调用方前的异常窗口）。
    /// </summary>
    internal sealed class OwnershipFakeProviderFactory : DbAccessProviderFactory
    {
        /// <summary>单例实例。</summary>
        public static readonly OwnershipFakeProviderFactory Instance = new OwnershipFakeProviderFactory();

        /// <summary>置 true 时下一次 ConfigureCommand 抛出，模拟提供程序级配置失败。</summary>
        public static bool ThrowOnConfigure { get; set; }

        /// <summary>置为非 null 时每次 ConfigureCommand 先回调该委托（测试捕获装配出的命令实例，执行后断言装配结果）。</summary>
        public static Action<DbCommand> ConfigureCapture { get; set; }

        private OwnershipFakeProviderFactory()
        {
        }

        public override DbProviderFactory DbProviderFactory => OwnershipFakeAdoFactory.Instance;

        public override IDbParameterBuilder ParameterBuilder => OwnershipFakeParameterBuilder.Instance;

        // 方言与 SQL 构建器沿用真实 SQLite 单例，执行核心依赖的参数上限与保存点行为与真库一致
        public override ISqlBuilder SqlBuilder => SqliteSqlBuilder.Instance;

        public override ISqlDialect SqlDialect => SqliteDialect.Instance;

        public override void ConfigureCommand(DbCommand command)
        {
            ConfigureCapture?.Invoke(command);

            if (ThrowOnConfigure)
                throw new InvalidOperationException("模拟命令装配失败。");
        }
    }

    /// <summary>
    /// 模拟参数构建器：经模拟 ADO 工厂产出带归属追踪的参数。
    /// </summary>
    internal sealed class OwnershipFakeParameterBuilder : DbParameterBuilderBase
    {
        /// <summary>单例实例。</summary>
        public static readonly OwnershipFakeParameterBuilder Instance = new OwnershipFakeParameterBuilder();

        private OwnershipFakeParameterBuilder()
            : base("@")
        {
        }

        public override DbProviderFactory ProviderFactory => OwnershipFakeAdoFactory.Instance;
    }

    /// <summary>
    /// 模拟 ADO.NET 提供程序工厂，产出模拟连接/命令/参数。
    /// </summary>
    internal sealed class OwnershipFakeAdoFactory : DbProviderFactory
    {
        /// <summary>单例实例。</summary>
        public static readonly OwnershipFakeAdoFactory Instance = new OwnershipFakeAdoFactory();

        private OwnershipFakeAdoFactory()
        {
        }

        public override DbConnection CreateConnection() => new OwnershipFakeDbConnection();

        public override DbCommand CreateCommand() => new OwnershipFakeDbCommand();

        public override DbParameter CreateParameter() => new OwnershipFakeDbParameter();

        public override DbDataAdapter CreateDataAdapter() => new OwnershipFakeDbDataAdapter();
    }

    /// <summary>
    /// 模拟数据库连接：每次 CreateDbCommand 产出独立命令实例，归属校验按命令隔离。
    /// </summary>
    internal sealed class OwnershipFakeDbConnection : DbConnection
    {
        private ConnectionState state = ConnectionState.Closed;

        public override string ConnectionString { get; set; } = string.Empty;

        public override string Database => "ownership-fake";

        public override string DataSource => "ownership-fake";

        public override string ServerVersion => "1.0";

        public override ConnectionState State => state;

        public override void ChangeDatabase(string databaseName)
        {
        }

        public override void Open() => state = ConnectionState.Open;

        public override void Close() => state = ConnectionState.Closed;

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new OwnershipFakeDbTransaction(this);

        protected override DbCommand CreateDbCommand() => new OwnershipFakeDbCommand();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                state = ConnectionState.Closed;
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>
    /// 模拟数据库事务：无真实事务操作。
    /// </summary>
    internal sealed class OwnershipFakeDbTransaction : DbTransaction
    {
        private readonly OwnershipFakeDbConnection connection;

        public OwnershipFakeDbTransaction(OwnershipFakeDbConnection connection)
        {
            this.connection = connection;
        }

        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        protected override DbConnection DbConnection => connection;

        public override void Commit()
        {
        }

        public override void Rollback()
        {
        }
    }

    /// <summary>
    /// 模拟数据库命令：执行无副作用返回固定值，参数集合为带归属校验的模拟实现。
    /// </summary>
    internal sealed class OwnershipFakeDbCommand : DbCommand
    {
        private readonly OwnershipFakeDbParameterCollection parameterCollection = new OwnershipFakeDbParameterCollection();

        public override string CommandText { get; set; } = string.Empty;

        public override int CommandTimeout { get; set; }

        public override CommandType CommandType { get; set; }

        public override UpdateRowSource UpdatedRowSource { get; set; }

        public override bool DesignTimeVisible { get; set; }

        protected override DbConnection DbConnection { get; set; }

        // 全限定 System.Data.Common 的参数集合类型，Xbc.DbAccess 命名空间下存在同名类型（框架自有 DbParameterCollection）
        protected override System.Data.Common.DbParameterCollection DbParameterCollection => parameterCollection;

        protected override DbTransaction DbTransaction { get; set; }

        public override void Cancel()
        {
        }

        public override void Prepare()
        {
        }

        protected override DbParameter CreateDbParameter() => new OwnershipFakeDbParameter();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => new OwnershipFakeDbDataReader();

        public override object ExecuteScalar() => 1;

        /// <summary>置 true 时 Dispose 抛出，模拟驱动命令释放失败。</summary>
        public static bool ThrowOnDispose { get; set; }

        /// <summary>置为非 null 时 ExecuteNonQuery 先执行该委托（模拟驱动执行完成后写回输出参数值），再返回受影响行数。</summary>
        public static Action<System.Data.Common.DbParameterCollection> ExecuteNonQueryOutputWriter { get; set; }

        public override int ExecuteNonQuery()
        {
            ExecuteNonQueryOutputWriter?.Invoke(parameterCollection);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && ThrowOnDispose)
                throw new InvalidOperationException("模拟命令释放失败。");

            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 模拟数据适配器：Fill 可注入异常，用于驱动 ExecuteDataSet 的填充失败路径。
    /// </summary>
    internal sealed class OwnershipFakeDbDataAdapter : DbDataAdapter
    {
        /// <summary>置为非 null 时 Fill 抛出，模拟适配器填充失败（驱动拒绝执行、连接中断等）。</summary>
        public static Exception FillException { get; set; }

        public override int Fill(DataSet dataSet)
        {
            if (FillException != null)
                throw FillException;

            return 0;
        }
    }

    /// <summary>
    /// 模拟数据库参数，记录当前所属集合，跨集合提交在 Add 时被拒绝（对齐 SqlClient 语义）。
    /// </summary>
    internal sealed class OwnershipFakeDbParameter : DbParameter
    {
        /// <summary>当前所属集合，从集合移除时置 null。</summary>
        internal System.Data.Common.DbParameterCollection BoundCollection { get; set; }

        public override DbType DbType { get; set; }

        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;

        public override bool IsNullable { get; set; }

        public override string ParameterName { get; set; }

        public override int Size { get; set; }

        public override string SourceColumn { get; set; } = string.Empty;

        public override bool SourceColumnNullMapping { get; set; }

        public override DataRowVersion SourceVersion { get; set; } = DataRowVersion.Current;

        public override object Value { get; set; }

        public override void ResetDbType()
        {
            DbType = DbType.Object;
        }
    }

    /// <summary>
    /// 模拟参数集合：维护参数与集合的归属关系，参数已属其他集合时 Add 抛出；
    /// 可注入按参数名的添加失败（部分加入语义，先加入的参数照常记录归属）。
    /// </summary>
    internal sealed class OwnershipFakeDbParameterCollection : System.Data.Common.DbParameterCollection
    {
        /// <summary>置为非 null 时，Add 该名称的参数抛出，模拟驱动拒绝绑定。</summary>
        public static string ThrowOnParameterName { get; set; }

        private readonly List<DbParameter> items = new List<DbParameter>();

        public override int Count => items.Count;

        public override object SyncRoot => ((System.Collections.ICollection)items).SyncRoot;

        public override int Add(object value)
        {
            var parameter = (DbParameter)value ?? throw new ArgumentNullException(nameof(value));

            if (ThrowOnParameterName != null && string.Equals(parameter.ParameterName, ThrowOnParameterName, StringComparison.Ordinal))
                throw new ArgumentException($"模拟参数添加失败，参数名 {parameter.ParameterName}。", nameof(value));

            if (parameter is OwnershipFakeDbParameter ownedParameter)
            {
                if (ownedParameter.BoundCollection != null && !ReferenceEquals(ownedParameter.BoundCollection, this))
                    throw new ArgumentException($"参数 {parameter.ParameterName} 已属于另一个参数集合。", nameof(value));

                ownedParameter.BoundCollection = this;
            }

            items.Add(parameter);
            return items.Count - 1;
        }

        public override void AddRange(Array values)
        {
            foreach (var value in values)
                Add(value);
        }

        public override void Clear()
        {
            // 归属随集合清空而解除，对齐真实驱动 Clear/Dispose 后参数可再次提交的语义
            foreach (var item in items)
            {
                if (item is OwnershipFakeDbParameter ownedParameter && ReferenceEquals(ownedParameter.BoundCollection, this))
                    ownedParameter.BoundCollection = null;
            }

            items.Clear();
        }

        public override bool Contains(object value) => items.Contains((DbParameter)value);

        public override bool Contains(string value) => IndexOf(value) >= 0;

        public override void CopyTo(Array array, int index) => ((System.Collections.ICollection)items).CopyTo(array, index);

        public override System.Collections.IEnumerator GetEnumerator() => items.GetEnumerator();

        public override int IndexOf(object value) => items.IndexOf((DbParameter)value);

        public override int IndexOf(string parameterName)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].ParameterName, parameterName, StringComparison.Ordinal))
                    return i;
            }

            return -1;
        }

        public override void Insert(int index, object value)
        {
            var parameter = (DbParameter)value ?? throw new ArgumentNullException(nameof(value));

            if (parameter is OwnershipFakeDbParameter ownedParameter)
                ownedParameter.BoundCollection = this;

            items.Insert(index, parameter);
        }

        public override void Remove(object value)
        {
            var parameter = (DbParameter)value ?? throw new ArgumentNullException(nameof(value));

            if (items.Remove(parameter) && parameter is OwnershipFakeDbParameter ownedParameter
                && ReferenceEquals(ownedParameter.BoundCollection, this))
                ownedParameter.BoundCollection = null;
        }

        public override void RemoveAt(int index) => Remove(items[index]);

        public override void RemoveAt(string parameterName) => RemoveAt(IndexOf(parameterName));

        protected override DbParameter GetParameter(int index) => items[index];

        protected override DbParameter GetParameter(string parameterName) => items[IndexOf(parameterName)];

        protected override void SetParameter(int index, DbParameter value) => items[index] = value;

        protected override void SetParameter(string parameterName, DbParameter value) => items[IndexOf(parameterName)] = value;
    }

    /// <summary>
    /// 模拟数据库读取器：空结果集，仅保证释放链路正常。
    /// </summary>
    internal sealed class OwnershipFakeDbDataReader : DbDataReader
    {
        private bool closed;

        public override int Depth => 0;

        public override int FieldCount => 0;

        public override bool HasRows => false;

        public override bool IsClosed => closed;

        public override int RecordsAffected => -1;

        public override object this[int ordinal] => throw new NotSupportedException();

        public override object this[string name] => throw new NotSupportedException();

        public override bool Read() => false;

        public override bool NextResult() => false;

        public override void Close() => closed = true;

        protected override void Dispose(bool disposing)
        {
            closed = true;
        }

        public override string GetName(int ordinal) => throw new NotSupportedException();

        public override int GetOrdinal(string name) => throw new NotSupportedException();

        public override string GetDataTypeName(int ordinal) => throw new NotSupportedException();

        public override Type GetFieldType(int ordinal) => throw new NotSupportedException();

        public override object GetValue(int ordinal) => throw new NotSupportedException();

        public override int GetValues(object[] values) => 0;

        public override bool IsDBNull(int ordinal) => throw new NotSupportedException();

        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();

        public override byte GetByte(int ordinal) => throw new NotSupportedException();

        public override char GetChar(int ordinal) => throw new NotSupportedException();

        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();

        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();

        public override double GetDouble(int ordinal) => throw new NotSupportedException();

        public override float GetFloat(int ordinal) => throw new NotSupportedException();

        public override short GetInt16(int ordinal) => throw new NotSupportedException();

        public override int GetInt32(int ordinal) => throw new NotSupportedException();

        public override long GetInt64(int ordinal) => throw new NotSupportedException();

        public override string GetString(int ordinal) => throw new NotSupportedException();

        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();

        public override long GetBytes(int ordinal, long dataOffset, byte[] buffer, int bufferOffset, int length) => throw new NotSupportedException();

        public override long GetChars(int ordinal, long dataOffset, char[] buffer, int bufferOffset, int length) => throw new NotSupportedException();

        public override System.Collections.IEnumerator GetEnumerator() => new List<object>().GetEnumerator();

        public override DataTable GetSchemaTable() => null!;
    }

    #endregion
}
