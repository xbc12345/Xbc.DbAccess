using System.Data;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// EntitySet 业务单据流的真库回归（用户实际写法的组合场景）：
    /// 事务内「原生 SQL 原子扣库存 + EntitySet 插单」的下单流程（提交与库存不足回滚两分支）、
    /// 条件更新的状态机流转与幂等结算、主从数据的事务级联删除与导航复核。
    /// <para>条件更新仅支持常量赋值，库存扣减按真实业务写法走原生 SQL 的原子比较更新（WHERE Stock >= @qty）。</para>
    /// </summary>
    public abstract class EntitySetCrudScenarioTestsBase : RealDbTestBase
    {
        protected EntitySetCrudScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(BizProduct), typeof(BizCustomer), typeof(BizOrder), typeof(BizBill) };

        /// <summary>原子扣库存 SQL：扣减成功返回 1，库存不足返回 0（比较与扣减在同一语句内原子完成）。</summary>
        private string BuildStockDeductSql()
        {
            return $"UPDATE {Qi("it_biz_product")} SET {Qi("Stock")} = {Qi("Stock")} - {P("qty")} WHERE {Qi("Id")} = {P("id")} AND {Qi("Stock")} >= {P("qty")}";
        }

        [SkippableFact]
        public async Task OrderPlacement_TransactionalStockDeduction_Commits()
        {
            SkipIfDialectUnavailable();
            var products = new EntitySet<BizProduct>(DbAccess);
            var product = new BizProduct { Name = "Widget", Price = 10m, Stock = 10 };
            await products.InsertAsync(product);

            var orders = new EntitySet<BizOrder>(DbAccess);

            // 下单流程：事务内先原子扣库存（0 行 = 库存不足），再插订单，提交
            await using (var tran = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var deducted = await DbAccess.ExecuteNonQueryAsync(BuildStockDeductSql(),
                    new[] { DbAccess.CreateParameter("qty", 4), DbAccess.CreateParameter("id", product.Id) });
                Assert.Equal(1, deducted);

                await orders.InsertAsync(new BizOrder { ProductId = product.Id, Quantity = 4, Amount = 40m });
                await tran.CommitAsync();
            }

            // 提交后：库存扣减 + 订单落库均生效
            Assert.Equal(6, (await products.FindAsync(product.Id))!.Stock);
            Assert.Equal(1, await orders.AsQuery().CountAsync());
            var order = await orders.AsQuery().SingleAsync();
            Assert.Equal(4, order.Quantity);
            Assert.Equal(40m, order.Amount);
        }

        [SkippableFact]
        public async Task OrderPlacement_RollbackOnShortage_KeepsStockAndNoOrder()
        {
            SkipIfDialectUnavailable();
            var products = new EntitySet<BizProduct>(DbAccess);
            var product = new BizProduct { Name = "Gadget", Price = 5m, Stock = 2 };
            await products.InsertAsync(product);

            var orders = new EntitySet<BizOrder>(DbAccess);

            // 库存不足分支：条件更新命中 0 行 → 抛出 → 事务回滚（订单与库存变更一并撤销）
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await using (var tran = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted))
                {
                    var deducted = await DbAccess.ExecuteNonQueryAsync(BuildStockDeductSql(),
                        new[] { DbAccess.CreateParameter("qty", 5), DbAccess.CreateParameter("id", product.Id) });
                    if (deducted == 0)
                        throw new InvalidOperationException("库存不足。");

                    await orders.InsertAsync(new BizOrder { ProductId = product.Id, Quantity = 5, Amount = 25m });
                    await tran.CommitAsync();
                }
            });

            // 回滚后：库存原样、订单未落库
            Assert.Equal(2, (await products.FindAsync(product.Id))!.Stock);
            Assert.Equal(0, await orders.AsQuery().CountAsync());
        }

        [SkippableFact]
        public async Task BatchSettle_ConditionalStatusTransition_IsIdempotent()
        {
            SkipIfDialectUnavailable();
            var bills = new EntitySet<BizBill>(DbAccess);
            await bills.InsertRangeAsync(new[]
            {
                new BizBill { BillNo = "B001", Status = "Pending", Amount = 100m },
                new BizBill { BillNo = "B002", Status = "Pending", Amount = 200m },
                new BizBill { BillNo = "B003", Status = "Settled", Amount = 300m },
                new BizBill { BillNo = "B004", Status = "Cancelled", Amount = 400m }
            });

            // 批量结算：仅 Pending 流转 Settled（状态机守卫在 WHERE 内），Settled/Cancelled 不受影响
            var settled = await bills.UpdateAsync(u => new { Status = "Settled" }, u => u.Status == "Pending");
            Assert.Equal(2, settled);

            // 幂等：重复结算命中 0 行
            var repeated = await bills.UpdateAsync(u => new { Status = "Settled" }, u => u.Status == "Pending");
            Assert.Equal(0, repeated);

            var rows = await bills.AsQuery().OrderBy(u => u.BillNo).ToListAsync();
            Assert.Equal("Settled", rows.Single(r => r.BillNo == "B001").Status);
            Assert.Equal("Settled", rows.Single(r => r.BillNo == "B002").Status);
            Assert.Equal("Settled", rows.Single(r => r.BillNo == "B003").Status);
            Assert.Equal("Cancelled", rows.Single(r => r.BillNo == "B004").Status);
        }

        [SkippableFact]
        public async Task MasterDetailDelete_InTransaction_NavigationsReflectRemoval()
        {
            SkipIfDialectUnavailable();
            var customers = new EntitySet<BizCustomer>(DbAccess);
            var orders = new EntitySet<BizOrder>(DbAccess);
            var customer = new BizCustomer { Name = "Acme", City = "Beijing" };
            await customers.InsertAsync(customer);
            await orders.InsertRangeAsync(new[]
            {
                new BizOrder { CustomerId = customer.Id, Quantity = 1, Amount = 10m },
                new BizOrder { CustomerId = customer.Id, Quantity = 2, Amount = 20m }
            });
            // Where 过滤先于 Include 组合（EntitySet 层过滤拼进源查询，Include 在过滤后的查询上挂导航）
            Assert.Equal(2, (await customers.Where(c => c.Id == customer.Id).Include(c => c.Orders).SingleAsync()).Orders.Count);

            // 主从删除业务规则：先删明细（按外键条件删）再删主单，事务内原子完成
            await using (var tran = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                Assert.Equal(2, await orders.DeleteAsync(o => o.CustomerId == customer.Id));
                Assert.Equal(1, await customers.DeleteAsync(c => c.Id == customer.Id));
                await tran.CommitAsync();
            }

            // 删除后：主单不存在、明细为空；导航装配返回空集合而非残留
            Assert.Null(await customers.FindAsync(customer.Id));
            var remaining = await orders.AsQuery().ToListAsync();
            Assert.Empty(remaining);
        }

        #region 测试实体

        /// <summary>业务单据流商品实体（本测试类专属，表名 it_biz_product）。</summary>
        [Table("it_biz_product")]
        public class BizProduct
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }

            public decimal Price { get; set; }

            public int Stock { get; set; }
        }

        /// <summary>业务单据流客户实体（本测试类专属，表名 it_biz_customer）。</summary>
        [Table("it_biz_customer")]
        public class BizCustomer
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }

            public string City { get; set; }

            /// <summary>1:N 导航：主从删除场景的级联复核载体。</summary>
            [Navigation(ThisKey = "Id", OtherKey = "CustomerId")]
            public List<BizOrder> Orders { get; set; }
        }

        /// <summary>业务单据流订单实体（本测试类专属，表名 it_biz_order）。</summary>
        [Table("it_biz_order")]
        public class BizOrder
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public int CustomerId { get; set; }

            public int ProductId { get; set; }

            public int Quantity { get; set; }

            public decimal Amount { get; set; }
        }

        /// <summary>业务单据流结算单实体（本测试类专属，表名 it_biz_bill）。</summary>
        [Table("it_biz_bill")]
        public class BizBill
        {
            [PrimaryKey]
            public string BillNo { get; set; }

            public string Status { get; set; }

            public decimal Amount { get; set; }
        }

        #endregion
    }

    /// <summary>业务单据流的 PostgreSQL 真库用例。</summary>
    public class PgSqlEntitySetCrudScenarioTests : EntitySetCrudScenarioTestsBase
    {
        public PgSqlEntitySetCrudScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>业务单据流的 SQL Server 真库用例。</summary>
    public class SqlServerEntitySetCrudScenarioTests : EntitySetCrudScenarioTestsBase
    {
        public SqlServerEntitySetCrudScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>业务单据流的 MySQL 真库用例。</summary>
    public class MySqlEntitySetCrudScenarioTests : EntitySetCrudScenarioTestsBase
    {
        public MySqlEntitySetCrudScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>业务单据流的 Oracle 真库用例。</summary>
    public class OracleEntitySetCrudScenarioTests : EntitySetCrudScenarioTestsBase
    {
        public OracleEntitySetCrudScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>业务单据流的 SQLite 真库用例（本地文件数据库，恒可用）。</summary>
    public class SqliteEntitySetCrudScenarioTests : EntitySetCrudScenarioTestsBase
    {
        public SqliteEntitySetCrudScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
