using Xbc.DbAccess.Entity;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;
using static Xbc.DbAccess.IntegrationTests.Infrastructure.RealDbDialect;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 外键引用完整性的真库回归（契约「删除不级联，被引用记录交由数据库外键约束处理」此前未经真库锁定；
    /// DdlGenerator 不生成外键，约束经测试自建 ALTER TABLE 附加）。
    /// <para>NO ACTION 外键下删除被引用主行的驱动异常与数据保全、先删明细再删主的合法路径、
    /// ON DELETE CASCADE 的级联删除语义。</para>
    /// <para>SQLite 经连接串 Foreign Keys=True 显式启用外键执行（SQLite 默认关闭外键约束）。</para>
    /// </summary>
    public abstract class ForeignKeyConstraintScenarioTestsBase : RealDbTestBase
    {
        protected ForeignKeyConstraintScenarioTestsBase(RealDbDialect dialect) : base(dialect)
        {
        }

        protected override Type[] EntityTypes => new[] { typeof(FkCustomer), typeof(FkOrder), typeof(FkCascadeOrder) };

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();

            if (Dialect == RealDbDialect.Sqlite)
            {
                // SQLite 不支持 ALTER TABLE ADD CONSTRAINT：重建表并在建表时内联外键定义
                // （类型规则对齐 DdlGenerator 的 SQLite 映射：自增主键 INTEGER PRIMARY KEY AUTOINCREMENT、decimal → NUMERIC）
                await DbAccess.ExecuteNonQueryAsync($"DROP TABLE {Qi("it_fk_order")}");
                await DbAccess.ExecuteNonQueryAsync(
                    $"CREATE TABLE {Qi("it_fk_order")} ({Qi("Id")} INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, {Qi("CustomerId")} INTEGER NOT NULL, {Qi("Amount")} NUMERIC NOT NULL, CONSTRAINT {Qi("fk_fk_order_customer")} FOREIGN KEY ({Qi("CustomerId")}) REFERENCES {Qi("it_fk_customer")} ({Qi("Id")}))");

                await DbAccess.ExecuteNonQueryAsync($"DROP TABLE {Qi("it_fk_cascade_order")}");
                await DbAccess.ExecuteNonQueryAsync(
                    $"CREATE TABLE {Qi("it_fk_cascade_order")} ({Qi("Id")} INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, {Qi("CustomerId")} INTEGER NOT NULL, {Qi("Amount")} NUMERIC NOT NULL, CONSTRAINT {Qi("fk_fk_cascade_order_customer")} FOREIGN KEY ({Qi("CustomerId")}) REFERENCES {Qi("it_fk_customer")} ({Qi("Id")}) ON DELETE CASCADE)");
                return;
            }

            // NO ACTION 外键（默认约束行为）：删除被引用主行被数据库拒绝
            await DbAccess.ExecuteNonQueryAsync(
                $"ALTER TABLE {Qi("it_fk_order")} ADD CONSTRAINT {Qi("fk_fk_order_customer")} " +
                $"FOREIGN KEY ({Qi("CustomerId")}) REFERENCES {Qi("it_fk_customer")} ({Qi("Id")})");

            // ON DELETE CASCADE 外键：删除主行级联删除明细行（真实业务的级联清理形态）
            await DbAccess.ExecuteNonQueryAsync(
                $"ALTER TABLE {Qi("it_fk_cascade_order")} ADD CONSTRAINT {Qi("fk_fk_cascade_order_customer")} " +
                $"FOREIGN KEY ({Qi("CustomerId")}) REFERENCES {Qi("it_fk_customer")} ({Qi("Id")}) ON DELETE CASCADE");
        }

        [SkippableFact]
        public async Task FkConstraint_DeleteReferencedRow_ThrowsAndPreservesData()
        {
            SkipIfDialectUnavailable();
            var customers = new EntitySet<FkCustomer>(DbAccess);
            var orders = new EntitySet<FkOrder>(DbAccess);

            var customer = new FkCustomer { Name = "Referenced" };
            await customers.InsertAsync(customer);
            await orders.InsertAsync(new FkOrder { CustomerId = customer.Id, Amount = 10m });

            // 删除被引用主行：数据库外键约束拒绝（驱动异常），主行与明细行数据保全
            await Assert.ThrowsAnyAsync<Exception>(() => customers.DeleteAsync(c => c.Id == customer.Id));

            Assert.Equal(1, await customers.AsQuery().CountAsync());
            Assert.Equal(1, await orders.AsQuery().CountAsync());

            // 合法路径：先删明细再删主
            await orders.DeleteAsync(o => o.CustomerId == customer.Id);
            Assert.Equal(1, await customers.DeleteAsync(c => c.Id == customer.Id));
            Assert.Equal(0, await customers.AsQuery().CountAsync());
        }

        [SkippableFact]
        public async Task FkCascade_DeleteCustomer_RemovesOrdersAutomatically()
        {
            SkipIfDialectUnavailable();
            var customers = new EntitySet<FkCustomer>(DbAccess);
            var cascadeOrders = new EntitySet<FkCascadeOrder>(DbAccess);

            var customer = new FkCustomer { Name = "Cascade" };
            await customers.InsertAsync(customer);
            await cascadeOrders.InsertRangeAsync(new[]
            {
                new FkCascadeOrder { CustomerId = customer.Id, Amount = 10m },
                new FkCascadeOrder { CustomerId = customer.Id, Amount = 20m }
            });

            // 删除主行：ON DELETE CASCADE 级联清除明细（数据库行为，框架不参与）
            Assert.Equal(1, await customers.DeleteAsync(c => c.Id == customer.Id));

            Assert.Equal(0, await cascadeOrders.AsQuery().CountAsync());
        }

        #region 测试实体

        /// <summary>外键场景客户实体（本测试类专属，表名 it_fk_customer；两张订单表共用引用目标）。</summary>
        [Table("it_fk_customer")]
        public class FkCustomer
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; }
        }

        /// <summary>外键场景订单实体（本测试类专属，表名 it_fk_order；NO ACTION 外键）。</summary>
        [Table("it_fk_order")]
        public class FkOrder
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public int CustomerId { get; set; }

            public decimal Amount { get; set; }
        }

        /// <summary>外键场景级联订单实体（本测试类专属，表名 it_fk_cascade_order；ON DELETE CASCADE 外键）。</summary>
        [Table("it_fk_cascade_order")]
        public class FkCascadeOrder
        {
            [PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public int CustomerId { get; set; }

            public decimal Amount { get; set; }
        }

        #endregion
    }

    /// <summary>外键场景的 PostgreSQL 真库用例。</summary>
    public class PgSqlForeignKeyConstraintScenarioTests : ForeignKeyConstraintScenarioTestsBase
    {
        public PgSqlForeignKeyConstraintScenarioTests() : base(PgSql)
        {
        }
    }

    /// <summary>外键场景的 SQL Server 真库用例。</summary>
    public class SqlServerForeignKeyConstraintScenarioTests : ForeignKeyConstraintScenarioTestsBase
    {
        public SqlServerForeignKeyConstraintScenarioTests() : base(RealDbDialect.SqlServer)
        {
        }
    }

    /// <summary>外键场景的 MySQL 真库用例。</summary>
    public class MySqlForeignKeyConstraintScenarioTests : ForeignKeyConstraintScenarioTestsBase
    {
        public MySqlForeignKeyConstraintScenarioTests() : base(RealDbDialect.MySql)
        {
        }
    }

    /// <summary>外键场景的 Oracle 真库用例。</summary>
    public class OracleForeignKeyConstraintScenarioTests : ForeignKeyConstraintScenarioTestsBase
    {
        public OracleForeignKeyConstraintScenarioTests() : base(RealDbDialect.Oracle)
        {
        }
    }

    /// <summary>外键场景的 SQLite 真库用例（本地文件数据库，恒可用；外键经连接串显式启用）。</summary>
    public class SqliteForeignKeyConstraintScenarioTests : ForeignKeyConstraintScenarioTestsBase
    {
        public SqliteForeignKeyConstraintScenarioTests() : base(RealDbDialect.Sqlite)
        {
        }
    }
}
