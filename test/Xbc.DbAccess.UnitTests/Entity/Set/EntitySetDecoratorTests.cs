using System.Data;
using System.Data.Common;
using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 实体层对自定义 IDbAccess 实现（装饰器）的守卫契约测试：EntitySet 构建期显式拒绝非框架实现
    /// （与 bulk 扩展层「接纳并优雅降级」的哲学不同——实体层经构造守卫拦截，避免推迟到首次写入才失败），
    /// 守卫同时保证逐条插入路径的可复用命令租约创建恒安全。
    /// </summary>
    public class EntitySetDecoratorTests : EntityTestBase
    {
        [XbcDbEntity.Table("DecoratorDocs")]
        public class DecoratorDoc
        {
            [XbcDbEntity.PrimaryKey]
            public int Id { get; set; }

            public string Name { get; set; } = string.Empty;
        }

        protected override Task InitializeDatabaseAsync()
        {
            return Task.CompletedTask;
        }

        [Fact]
        public void Set_装饰器实现_构建期显式拒绝()
        {
            var decorator = new DelegatingDbAccess(DbAccess);

            var exception = Assert.Throws<NotSupportedException>(() => decorator.Set<DecoratorDoc>());

            Assert.Contains("仅支持框架的 DbAccess 实现", exception.Message);
        }

        /// <summary>
        /// 测试用 IDbAccess 装饰器：全成员委托给内部实现，模拟用户把框架实例包装进自己架构的场景。
        /// </summary>
        private sealed class DelegatingDbAccess : IDbAccess
        {
            private readonly IDbAccess inner;

            public DelegatingDbAccess(IDbAccess inner)
            {
                this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            }

            public DbAccessProviderFactory ProviderFactory => inner.ProviderFactory;

            public IDbAccessFactory Factory => inner.Factory;

            public int? CommandTimeout
            {
                get => inner.CommandTimeout;
                set => inner.CommandTimeout = value;
            }

            public Task<IDbConnectionScope> BeginConnectionScopeAsync(CancellationToken cancellationToken = default)
                => inner.BeginConnectionScopeAsync(cancellationToken);

            public Task<DbTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default)
                => inner.BeginTransactionAsync(isolationLevel, cancellationToken);

            public Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
                => inner.ExecuteNonQueryAsync(sql, parameters, cancellationToken);

            public Task<int> ExecuteNonQueryAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
                => inner.ExecuteNonQueryAsync(sql, commandType, parameters, cancellationToken);

            public Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
                => inner.ExecuteScalarAsync(sql, parameters, cancellationToken);

            public Task<object> ExecuteScalarAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
                => inner.ExecuteScalarAsync(sql, commandType, parameters, cancellationToken);

            public Task<DbDataReader> ExecuteReaderAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
                => inner.ExecuteReaderAsync(sql, parameters, cancellationToken);

            public Task<DbDataReader> ExecuteReaderAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
                => inner.ExecuteReaderAsync(sql, commandType, parameters, cancellationToken);

            public Task<DataSet> ExecuteDataSetAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
                => inner.ExecuteDataSetAsync(sql, parameters, cancellationToken);

            public Task<DataSet> ExecuteDataSetAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
                => inner.ExecuteDataSetAsync(sql, commandType, parameters, cancellationToken);

            public void Dispose() => inner.Dispose();
        }
    }
}
