using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// EntitySet 写路径 1:1 导航外键同步的 SQLite 真库集成测试：
    /// 共享主键模式（本方键列为主键）的反向回填、常规模式（本方键列为外键）的正向回填与边界行为，
    /// 经真实 InsertAsync 触发同步并验证落库结果。
    /// </summary>
    public class EntitySetNavigationSyncTests : EntityTestBase
    {
        #region 测试实体

        /// <summary>
        /// 共享主键 1:1 订单：本方键列即主键（ThisKey/OtherKey 均为 Id），主键即外键。
        /// </summary>
        [XbcDbEntity.Table("SharedPkOrders")]
        public class SharedPkOrder
        {
            [XbcDbEntity.PrimaryKey]
            public int Id { get; set; }

            public string Name { get; set; } = string.Empty;

            [XbcDbEntity.Navigation(ThisKey = "Id", OtherKey = "Id")]
            public SharedPkOrderDetail Detail { get; set; }
        }

        /// <summary>
        /// 共享主键 1:1 明细：主键与订单主键物理同值。
        /// </summary>
        [XbcDbEntity.Table("SharedPkOrderDetails")]
        public class SharedPkOrderDetail
        {
            [XbcDbEntity.PrimaryKey]
            public int Id { get; set; }

            public string Note { get; set; }
        }

        /// <summary>
        /// 常规 1:1 发货单：本方键列为外键（ProfileId），对方键列为对方主键。
        /// </summary>
        [XbcDbEntity.Table("FkShipments")]
        public class Shipment
        {
            [XbcDbEntity.PrimaryKey]
            public int Id { get; set; }

            public int ProfileId { get; set; }

            [XbcDbEntity.Navigation(ThisKey = "ProfileId", OtherKey = "Id")]
            public ShipProfile Profile { get; set; }
        }

        [XbcDbEntity.Table("FkShipProfiles")]
        public class ShipProfile
        {
            [XbcDbEntity.PrimaryKey]
            public int Id { get; set; }

            public string Title { get; set; } = string.Empty;
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE SharedPkOrders (
                    Id INTEGER PRIMARY KEY,
                    Name TEXT NOT NULL
                );
                CREATE TABLE SharedPkOrderDetails (
                    Id INTEGER PRIMARY KEY,
                    Note TEXT NULL
                );
                CREATE TABLE FkShipments (
                    Id INTEGER PRIMARY KEY,
                    ProfileId INTEGER NOT NULL
                );
                CREATE TABLE FkShipProfiles (
                    Id INTEGER PRIMARY KEY,
                    Title TEXT NOT NULL
                );
            ");
        }

        [Fact]
        public async Task Insert_SharedPrimaryKeyOneToOne_BackfillsDetailKeyFromOrderKey()
        {
            var detail = new SharedPkOrderDetail { Note = "packed" };// Id 保持默认值
            var order = new SharedPkOrder { Id = 7, Name = "o7", Detail = detail };

            await DbAccess.Set<SharedPkOrder>().InsertAsync(order);

            // 共享主键反向回填：本方主键有值、对方键列为默认值时，本方键值回填到对方键列（纯内存同步，插入前完成）
            Assert.Equal(7, detail.Id);

            await DbAccess.Set<SharedPkOrderDetail>().InsertAsync(detail);

            // 两表主键同值落库：反向回填值真实写入 SQL
            var orders = await DbAccess.FromSql<SharedPkOrder>("SELECT * FROM SharedPkOrders").ToListAsync();
            var details = await DbAccess.FromSql<SharedPkOrderDetail>("SELECT * FROM SharedPkOrderDetails").ToListAsync();

            Assert.Single(orders);
            Assert.Single(details);
            Assert.Equal(7, orders[0].Id);
            Assert.Equal(7, details[0].Id);
            Assert.Equal("packed", details[0].Note);
        }

        [Fact]
        public async Task Insert_RegularOneToOne_DefaultForeignKeyColumn_BackfillsFromReferenceKey()
        {
            var profile = new ShipProfile { Id = 3, Title = "standard" };
            await DbAccess.Set<ShipProfile>().InsertAsync(profile);

            var shipment = new Shipment { Id = 100, Profile = profile };// ProfileId 保持默认值
            await DbAccess.Set<Shipment>().InsertAsync(shipment);

            // 常规正向回填：本方键列默认值时由对方键值回填
            Assert.Equal(3, shipment.ProfileId);

            // 落库的外键值为回填值而非默认值 0
            var rows = await DbAccess.FromSql<Shipment>("SELECT * FROM FkShipments").ToListAsync();

            Assert.Single(rows);
            Assert.Equal(100, rows[0].Id);
            Assert.Equal(3, rows[0].ProfileId);
        }

        [Fact]
        public async Task Insert_RegularOneToOne_ReferencePrimaryKeyNotBackfilled()
        {
            var profile = new ShipProfile { Title = "draft" };// Id 保持默认值
            var shipment = new Shipment { Id = 101, ProfileId = 5, Profile = profile };

            await DbAccess.Set<Shipment>().InsertAsync(shipment);

            // 常规模式的对方键列为对方主键，反向回填等于框架写对方主键，不执行
            Assert.Equal(0, profile.Id);
        }

        [Fact]
        public async Task Insert_OneToOneBothKeyColumnsSet_NothingOverwritten()
        {
            var detail = new SharedPkOrderDetail { Id = 9, Note = "same" };
            var order = new SharedPkOrder { Id = 9, Name = "o9", Detail = detail };

            await DbAccess.Set<SharedPkOrder>().InsertAsync(order);
            await DbAccess.Set<SharedPkOrderDetail>().InsertAsync(detail);

            // 两端键列均已有值：以本方为准，不做任何覆盖
            Assert.Equal(9, detail.Id);

            var details = await DbAccess.FromSql<SharedPkOrderDetail>("SELECT * FROM SharedPkOrderDetails").ToListAsync();

            Assert.Single(details);
            Assert.Equal(9, details[0].Id);
        }
    }
}
