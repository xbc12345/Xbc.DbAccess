using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 共享主键 1:1（主键即外键，如 OrderDetail.OrderId 与订单主键同值）的真实执行装配测试：
    /// 元数据构建放行（显式指定 ThisKey 命中主键 → 共享主键模式）与写侧回填已有覆盖，
    /// 此处验证读侧 Include 双向装配与 ThenInclude 跨跳回引的身份语义。
    /// </summary>
    public class NavigationSharedPrimaryKeyTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("SpkOrders")]
        public class SpkOrder
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int OrderId { get; set; }
            public string OrderNo { get; set; }

            // 共享主键 1:1：本方主键 OrderId 即对方主键 SpkOrderDetail.OrderId
            // （ThisKey 显式命中本方主键 → 共享主键模式放行；约定推断 "DetailId" 不符，须显式指定）
            [Navigation(ThisKey = "OrderId", OtherKey = "OrderId")]
            public SpkOrderDetail Detail { get; set; }
        }

        [XbcDbEntity.Table("SpkOrderDetails")]
        public class SpkOrderDetail
        {
            [XbcDbEntity.PrimaryKey]// 共享主键：与订单主键同值，非自增
            public int OrderId { get; set; }
            public decimal Amount { get; set; }

            // 反向共享主键 1:1：本方主键即外键 → 对方主键 OrderId
            // （约定推断 ThisKey = "OrderId" 会命中本方主键被构建期拦截，显式指定即共享主键意图信号）
            [Navigation(ThisKey = "OrderId", OtherKey = "OrderId")]
            public SpkOrder Order { get; set; }
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE SpkOrders (
                    OrderId INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderNo TEXT NOT NULL
                );
                CREATE TABLE SpkOrderDetails (
                    OrderId INTEGER PRIMARY KEY,
                    Amount REAL NOT NULL
                );
                INSERT INTO SpkOrders (OrderNo) VALUES ('SO-001');
                INSERT INTO SpkOrders (OrderNo) VALUES ('SO-002');
                INSERT INTO SpkOrders (OrderNo) VALUES ('SO-003');
                INSERT INTO SpkOrderDetails (OrderId, Amount) VALUES (1, 100.50);
                INSERT INTO SpkOrderDetails (OrderId, Amount) VALUES (2, 200.00);
            ");
        }

        [Fact]
        public async Task Include_SharedPrimaryKey_OrderToDetail()
        {
            // 正向：订单按主键同值装配明细；无明细的订单 1:1 保持 null
            var orders = await DbAccess.FromSql<SpkOrder>("SELECT * FROM SpkOrders")
                .Include(o => o.Detail)
                .ToListAsync();

            Assert.Equal(3, orders.Count);

            Assert.NotNull(orders[0].Detail);
            Assert.Equal(1, orders[0].Detail.OrderId);
            Assert.Equal(100.50m, orders[0].Detail.Amount);

            Assert.NotNull(orders[1].Detail);
            Assert.Equal(2, orders[1].Detail.OrderId);
            Assert.Equal(200.00m, orders[1].Detail.Amount);

            Assert.Null(orders[2].Detail);
        }

        [Fact]
        public async Task Include_SharedPrimaryKey_DetailToOrder()
        {
            // 反向：明细按主键同值装配回订单引用
            var details = await DbAccess.FromSql<SpkOrderDetail>("SELECT * FROM SpkOrderDetails")
                .Include(d => d.Order)
                .ToListAsync();

            Assert.Equal(2, details.Count);

            Assert.NotNull(details[0].Order);
            Assert.Equal(1, details[0].Order.OrderId);
            Assert.Equal("SO-001", details[0].Order.OrderNo);

            Assert.NotNull(details[1].Order);
            Assert.Equal(2, details[1].Order.OrderId);
            Assert.Equal("SO-002", details[1].Order.OrderNo);
        }

        [Fact]
        public async Task Include_SharedPrimaryKey_ThenInclude_BackToOrder_IdentityAcrossHops()
        {
            // 双向链：Order → Detail → Order，回引订单装配成功；
            // 根订单与回引订单是两次独立物化的不同实例（装配不做身份解析），比较须按键值
            var orders = await DbAccess.FromSql<SpkOrder>("SELECT * FROM SpkOrders")
                .Include(o => o.Detail)
                .ThenInclude(d => d.Order)
                .ToListAsync();

            var root = orders[0];

            Assert.NotNull(root.Detail);
            Assert.NotNull(root.Detail.Order);
            Assert.Equal("SO-001", root.Detail.Order.OrderNo);

            // 跨跳身份语义：同一数据库行的根实例与回引实例不同
            Assert.NotSame(root, root.Detail.Order);
            Assert.Equal(root.OrderId, root.Detail.Order.OrderId);
        }
    }
}
