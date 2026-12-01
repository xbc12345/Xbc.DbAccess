using Moq;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Connections.Scopes
{
    /// <summary>
    /// 连接作用域管理器补充覆盖测试：管理器释放期间作用域释放异常的吞并路径。
    /// </summary>
    public class DbConnectionScopeManagerCoverageTests
    {
        [Fact]
        public async Task Manager_Dispose_InnerConnectionDisposeThrows_SwallowsViaWrapper()
        {
            // 根作用域持有框架连接包装器（生产唯一形态），内部连接销毁异常由 DisposeInternal 兜底，管理器排空不外抛
            var stub = new StubDbConnection { DisposeException = new InvalidOperationException("连接销毁失败") };
            var connection = new DefaultDbConnection(stub);
            var mockConnectionManager = new Mock<IDbConnectionManager>();
            _ = mockConnectionManager
                .Setup(m => m.GetOrCreateAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(connection);

            var manager = new DbConnectionScopeManager(mockConnectionManager.Object);
            _ = await manager.CreateScopeAsync(Guid.NewGuid());

            Exception exception = Record.Exception(manager.Dispose);

            Assert.Null(exception);
            Assert.True(manager.IsDisposed);
            _ = Assert.Throws<ObjectDisposedException>(() => manager.CurrentScope);
        }
    }
}
