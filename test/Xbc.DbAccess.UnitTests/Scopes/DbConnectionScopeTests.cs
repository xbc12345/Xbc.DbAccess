using Moq;
using System.Data.Common;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Connections.Scopes
{
    /// <summary>
    /// DbConnectionScope 的单元测试。
    /// </summary>
    public class DbConnectionScopeTests
    {
        #region 构造函数测试 - 根作用域

        [Fact]
        public void Constructor_RootScope_SetsProperties()
        {
            var mockConnection = new Mock<DbConnection>();
            var scope = new DbConnectionScope(mockConnection.Object, true, Guid.NewGuid());

            Assert.NotEqual(Guid.Empty, scope.ScopeId);
        }

        #endregion

        #region 构造函数测试 - 子作用域

        [Fact]
        public void Constructor_ChildScope_SetsProperties()
        {
            var mockConnection = new Mock<DbConnection>();
            var parentScope = new DbConnectionScope(mockConnection.Object, true, Guid.NewGuid());
            var childScope = new DbConnectionScope(parentScope, Guid.NewGuid());

            Assert.NotEqual(Guid.Empty, childScope.ScopeId);
        }

        #endregion

        #region LifecycleEnded 事件测试

        [Fact]
        public void LifecycleEnded_WhenDisposed_RaisesEvent()
        {
            var mockConnection = new Mock<DbConnection>();
            var scope = new DbConnectionScope(mockConnection.Object, true, Guid.NewGuid());
            var eventRaised = false;

            scope.LifecycleEnded += (sender, e) =>
            {
                eventRaised = true;
            };

            scope.Dispose();

            Assert.True(eventRaised);
        }

        #endregion
    }
}
