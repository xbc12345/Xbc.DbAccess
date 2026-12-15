using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 导航装配与查询链点的真实业务组合场景测试：
    /// Distinct 去重 + Include（join 查询去重后装载子对象）、Skip/Take 分页窗口 + Include（分页列表带子对象，
    /// 窗口与 Include 任意顺序混用）、主从单据全流程剧本（事务落库 → Include 回查 → 改单 → 撤销明细 → 回滚无残留）。
    /// </summary>
    public class NavigationCombinationScenarioTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("ComboOrders")]
        public class ComboOrder
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int OrderId { get; set; }
            public string OrderNo { get; set; }

            // 1:N：本方主键 OrderId ↔ 明细外键 OrderId（约定推断 "ComboOrderId" 不符，显式指定）
            [Navigation(OtherKey = "OrderId")]
            public List<ComboOrderDetail> Details { get; set; }
        }

        [XbcDbEntity.Table("ComboOrderDetails")]
        public class ComboOrderDetail
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int DetailId { get; set; }
            public int OrderId { get; set; }
            public string ProductName { get; set; }
            public decimal Price { get; set; }
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE ComboOrders (
                    OrderId INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderNo TEXT NOT NULL
                );
                CREATE TABLE ComboOrderDetails (
                    DetailId INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderId INTEGER NOT NULL,
                    ProductName TEXT NOT NULL,
                    Price REAL NOT NULL
                );
                INSERT INTO ComboOrders (OrderNo) VALUES ('SO-001');
                INSERT INTO ComboOrders (OrderNo) VALUES ('SO-002');
                INSERT INTO ComboOrders (OrderNo) VALUES ('SO-003');
                INSERT INTO ComboOrders (OrderNo) VALUES ('SO-004');
                INSERT INTO ComboOrderDetails (OrderId, ProductName, Price) VALUES (1, '键盘', 199.00);
                INSERT INTO ComboOrderDetails (OrderId, ProductName, Price) VALUES (1, '鼠标', 99.00);
                INSERT INTO ComboOrderDetails (OrderId, ProductName, Price) VALUES (2, '显示器', 1299.00);
                INSERT INTO ComboOrderDetails (OrderId, ProductName, Price) VALUES (3, '耳机', 299.00);
            ");
        }

        #region Distinct + Include

        [Fact]
        public async Task Distinct_ThenInclude_JoinDeduplicatedRoots_AssembleChildren()
        {
            // 真实场景：明细 JOIN 查询使根行按明细数重复（订单1 两行、订单2/3 各一行），
            // Distinct 按全部结果列去重后 3 个根订单，再按去重后的键装配明细（先去重、后装配契约）
            var orders = await DbAccess.FromSql<ComboOrder>(
                    "SELECT o.* FROM ComboOrders o INNER JOIN ComboOrderDetails d ON d.OrderId = o.OrderId")
                .Distinct()
                .Include(o => o.Details)
                .ToListAsync();

            // 订单4 无明细不出现在 JOIN 结果中
            Assert.Equal(3, orders.Count);
            Assert.DoesNotContain(orders, o => o.OrderId == 4);

            var order1 = orders.Single(o => o.OrderId == 1);
            Assert.Equal(2, order1.Details.Count);
            Assert.Equal(new[] { "键盘", "鼠标" }, order1.Details.Select(d => d.ProductName).OrderBy(n => n, StringComparer.Ordinal).ToList());

            Assert.Single(orders.Single(o => o.OrderId == 2).Details);
            Assert.Single(orders.Single(o => o.OrderId == 3).Details);
        }

        #endregion

        #region Skip/Take 窗口 + Include

        [Fact]
        public async Task Window_SkipTake_ThenInclude_PagedListAssemblesChildren()
        {
            // 分页列表带子对象：查询级窗口（OrderBy + Skip/Take）截取第 2 页，Include 装配页内订单的明细
            var page = await DbAccess.FromSql<ComboOrder>("SELECT * FROM ComboOrders")
                .OrderBy(o => o.OrderId)
                .Skip(1)
                .Take(2)
                .Include(o => o.Details)
                .ToListAsync();

            Assert.Equal(2, page.Count);
            Assert.Equal(new[] { 2, 3 }, page.Select(o => o.OrderId).ToList());

            var order2 = page[0];
            Assert.Single(order2.Details);
            Assert.Equal("显示器", order2.Details[0].ProductName);

            var order3 = page[1];
            Assert.Single(order3.Details);
            Assert.Equal(299.00m, order3.Details[0].Price);
        }

        [Fact]
        public async Task Include_ThenWindow_MixedChainOrder_AssemblesOnWindowedPage()
        {
            // 混用契约：Include 先、窗口后（另一方向），装配语义与窗口语义互不影响；
            // 页内无子行的订单（订单4）装配空列表而非 null
            var page = await DbAccess.FromSql<ComboOrder>("SELECT * FROM ComboOrders")
                .Include(o => o.Details)
                .OrderBy(o => o.OrderId)
                .Skip(2)
                .Take(2)
                .ToListAsync();

            Assert.Equal(2, page.Count);
            Assert.Equal(new[] { 3, 4 }, page.Select(o => o.OrderId).ToList());

            Assert.Single(page[0].Details);
            Assert.NotNull(page[1].Details);
            Assert.Empty(page[1].Details);
        }

        #endregion

        #region 主从单据业务剧本

        [Fact]
        public async Task MasterDetail_TransactionalInsert_QueryUpdateRevoke_FullScenario()
        {
            // ① 事务内落库：主表插入（自增回填 + 1:N 外键同步回填明细 OrderId），明细批量入库
            var orderSet = DbAccess.Set<ComboOrder>();
            var detailSet = DbAccess.Set<ComboOrderDetail>();

            var order = new ComboOrder
            {
                OrderNo = "SO-100",
                Details = new List<ComboOrderDetail>
                {
                    new ComboOrderDetail { ProductName = "键盘", Price = 199.00m },
                    new ComboOrderDetail { ProductName = "鼠标", Price = 99.00m },
                }
            };

            using (var transaction = await DbAccess.BeginTransactionAsync())
            {
                await orderSet.InsertAsync(order);

                // 外键同步回填后明细已携带主表键，随主表同一事务入库
                Assert.All(order.Details, d => Assert.Equal(order.OrderId, d.OrderId));
                await detailSet.InsertRangeAsync(order.Details);

                transaction.Commit();
            }

            // ② Include 回查：主从一次装配
            var loaded = await DbAccess.FromSql<ComboOrder>("SELECT * FROM ComboOrders WHERE OrderId = @id", new { id = order.OrderId })
                .Include(o => o.Details)
                .FirstOrDefaultAsync();

            Assert.NotNull(loaded);
            Assert.Equal("SO-100", loaded.OrderNo);
            Assert.Equal(2, loaded.Details.Count);

            // ③ 改单：主表更新 + 追加一条明细
            loaded.OrderNo = "SO-100-R1";
            await orderSet.UpdateAsync(loaded);
            await detailSet.InsertAsync(new ComboOrderDetail { OrderId = loaded.OrderId, ProductName = "耳机", Price = 299.00m });

            // ④ 撤销一条明细：条件删除中间从表行
            var revoked = await detailSet.DeleteAsync(d => d.OrderId == loaded.OrderId && d.ProductName == "键盘");
            Assert.Equal(1, revoked);

            // ⑤ 再回查断言最终态
            var final = await DbAccess.FromSql<ComboOrder>("SELECT * FROM ComboOrders WHERE OrderId = @id", new { id = loaded.OrderId })
                .Include(o => o.Details)
                .FirstOrDefaultAsync();

            Assert.NotNull(final);
            Assert.Equal("SO-100-R1", final.OrderNo);
            Assert.Equal(2, final.Details.Count);
            Assert.Equal(new[] { "耳机", "鼠标" },
                final.Details.Select(d => d.ProductName).OrderBy(n => n, StringComparer.Ordinal).ToList());
        }

        [Fact]
        public async Task MasterDetail_TransactionRollback_LeavesNoResidue()
        {
            // 落库事务回滚：主从行全部丢弃，种子数据不受影响
            var orderSet = DbAccess.Set<ComboOrder>();
            var detailSet = DbAccess.Set<ComboOrderDetail>();

            var order = new ComboOrder
            {
                OrderNo = "SO-ROLLBACK",
                Details = new List<ComboOrderDetail>
                {
                    new ComboOrderDetail { ProductName = "待回滚", Price = 1.00m },
                }
            };

            using (var transaction = await DbAccess.BeginTransactionAsync())
            {
                await orderSet.InsertAsync(order);
                await detailSet.InsertRangeAsync(order.Details);

                // 不提交，Dispose 回滚
            }

            Assert.Equal(4L, await DbAccess.ExecuteScalarAsync("SELECT COUNT(*) FROM ComboOrders"));
            Assert.Equal(4L, await DbAccess.ExecuteScalarAsync("SELECT COUNT(*) FROM ComboOrderDetails"));
            Assert.DoesNotContain("SO-ROLLBACK",
                (await DbAccess.ExecuteScalarAsync("SELECT GROUP_CONCAT(OrderNo) FROM ComboOrders") as string) ?? string.Empty);
        }

        #endregion
    }
}
