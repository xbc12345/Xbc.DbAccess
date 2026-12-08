using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 导航键 × 全局转换器（DbValueConverterRegistry，string 类型）导致两端键列存储域分裂的构建期拦截回归测试。
    /// <para>场景：两端键列为 string 时注册「属性值加 g: 前缀」的全局转换器后——角色列（主键/令牌/自增）
    /// 在 ConvertToDb 与读取映射两侧短路排除全局转换器（原样存储），普通键列则应用全局转换器（存储变形），
    /// 两端键列存储域分裂使导航 IN 查询永不命中而静默为空（1:N 集合为空、1:1 引用为 null）。</para>
    /// <para>场景在元数据构建期显式拦截：EntityMetadataCache 构建抛 InvalidOperationException
    ///（消息含导航属性名与键列名）；列级与全局转换器经 HasConverterTransform 一并拦截，枚举键列不豁免。</para>
    /// <para>对照项不注册转换器验证同一场景两端存储域一致时导航装配正常，证明拦截确由全局转换器引发。</para>
    /// <para>全局转换器为进程级静态状态，本类挂入 DbValueConverterRegistrySerial 串行集合并在测试前后注销，避免污染其他测试。</para>
    /// </summary>
    [Collection("DbValueConverterRegistrySerial")]
    public class NavigationGlobalConverterDomainTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("NavConvCustomers")]
        public class NavConvCustomer
        {
            [XbcDbEntity.PrimaryKey]
            public string Id { get; set; }

            public string Name { get; set; }

            // 1:N：本方主键 Id → 对方外键 CustomerId
            [XbcDbEntity.Navigation(ThisKey = "Id", OtherKey = "CustomerId")]
            public List<NavConvOrder> Orders { get; set; }
        }

        [XbcDbEntity.Table("NavConvOrders")]
        public class NavConvOrder
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int OrderId { get; set; }

            public string CustomerId { get; set; }
            public string ProductName { get; set; }

            // 1:1：本方外键 CustomerId → 对方主键 Id
            [XbcDbEntity.Navigation(ThisKey = "CustomerId", OtherKey = "Id")]
            public NavConvCustomer Customer { get; set; }
        }

        // 构建期拦截断言用的替身：仅含单一导航形态的实体对（断言为纯元数据构建，无需建表）。
        // 与 NavConvCustomer/NavConvOrder 分离的原因：NavConvCustomer 与 NavConvOrder 互为导航对方，
        // 元数据构建递归先触发对方 1:1 导航的拦截，1:N 与 1:1 两条用例无法各自断言触发的导航属性名

        [XbcDbEntity.Table("NavConvOneToManyCustomers")]
        public class NavConvOneToManyCustomer
        {
            [XbcDbEntity.PrimaryKey]
            public string Id { get; set; }

            public string Name { get; set; }

            // 仅 1:N：本方主键 Id → 对方外键 CustomerId
            [XbcDbEntity.Navigation(ThisKey = "Id", OtherKey = "CustomerId")]
            public List<NavConvOneToManyOrder> Orders { get; set; }
        }

        [XbcDbEntity.Table("NavConvOneToManyOrders")]
        public class NavConvOneToManyOrder
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int OrderId { get; set; }

            public string CustomerId { get; set; }
            public string ProductName { get; set; }
        }

        [XbcDbEntity.Table("NavConvOneToOneOrders")]
        public class NavConvOneToOneOrder
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int OrderId { get; set; }

            public string CustomerId { get; set; }

            // 仅 1:1：本方外键 CustomerId → 对方主键 Id
            [XbcDbEntity.Navigation(ThisKey = "CustomerId", OtherKey = "Id")]
            public NavConvOneToOneCustomer Customer { get; set; }
        }

        [XbcDbEntity.Table("NavConvOneToOneCustomers")]
        public class NavConvOneToOneCustomer
        {
            [XbcDbEntity.PrimaryKey]
            public string Id { get; set; }

            public string Name { get; set; }
        }

        /// <summary>
        /// 全局 string 转换器：属性域与存储域非恒等——写入加 g: 前缀、读取剥前缀（模拟编码/加密类存储变形），
        /// null/DBNull/空串守卫由转换器实现自行处理。
        /// </summary>
        public class GlobalPrefixTextConverter : IDbValueConverter<string>
        {
            // null/DBNull/空串双向守卫：null→null、空串恒空串，非空业务值加 g: 前缀
            public object ConvertTo(string value) => value == null || value.Length == 0 ? value! : "g:" + value;

            public string ConvertFrom(object dbValue)
            {
                if (dbValue is null || dbValue is DBNull) return null!;
                var text = (string)dbValue;
                return text.Length == 0 ? text : text.Substring(2);
            }
        }

        #endregion

        public NavigationGlobalConverterDomainTests()
        {
            // 串行集合内先行清理，避免前序测试残留
            DbValueConverterRegistry.Unregister<string>();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            // 兜底注销，避免污染其他测试类（如 ColumnMetadataTests 读取全局转换器）
            DbValueConverterRegistry.Unregister<string>();
        }

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE NavConvCustomers (
                    Id TEXT NOT NULL PRIMARY KEY,
                    Name TEXT
                );
                CREATE TABLE NavConvOrders (
                    OrderId INTEGER PRIMARY KEY AUTOINCREMENT,
                    CustomerId TEXT NOT NULL,
                    ProductName TEXT
                );
            ");
        }

        #region 构建期拦截验证

        [Fact]
        public void MetadataBuild_OneToMany_键列经全局转换器变换_构建期抛InvalidOperationException()
        {
            DbValueConverterRegistry.Register<string>(new GlobalPrefixTextConverter());
            try
            {
                // 本方主键 Id（角色列）写读两侧短路排除全局转换器（原样存储），
                // 对方外键 CustomerId（普通列）应用全局转换器（变形存储），两端键列存储域分裂
                // 使导航 IN 查询永不命中而静默为空（集合导航恒为空），元数据构建期显式拦截
                var exception = Assert.Throws<InvalidOperationException>(
                    () => EntityMetadataCache.GetMetadata(typeof(NavConvOneToManyCustomer)));

                Assert.Contains("Orders", exception.Message);
                Assert.Contains("'Id'", exception.Message);
            }
            finally
            {
                DbValueConverterRegistry.Unregister<string>();
            }
        }

        [Fact]
        public void MetadataBuild_OneToOne_键列经全局转换器变换_构建期抛InvalidOperationException()
        {
            DbValueConverterRegistry.Register<string>(new GlobalPrefixTextConverter());
            try
            {
                // 本方外键 CustomerId（普通列）应用全局转换器（变形存储），
                // 对方主键 Id（角色列）短路排除全局转换器（原样存储），两端键列存储域分裂
                // 使导航 IN 查询永不命中而静默为空（引用导航恒为 null），元数据构建期显式拦截
                var exception = Assert.Throws<InvalidOperationException>(
                    () => EntityMetadataCache.GetMetadata(typeof(NavConvOneToOneOrder)));

                Assert.Contains("Customer", exception.Message);
                Assert.Contains("'CustomerId'", exception.Message);
            }
            finally
            {
                DbValueConverterRegistry.Unregister<string>();
            }
        }

        #endregion

        #region 无全局转换器对照

        [Fact]
        public async Task Include_OneToMany_无全局转换器_集合导航正常()
        {
            // 对照：不注册全局转换器，两端键存储域一致（均原样），同一场景导航装配正常
            await DbAccess.Set<NavConvCustomer>().InsertAsync(new NavConvCustomer { Id = "C1", Name = "Alice" });
            await DbAccess.Set<NavConvOrder>().InsertAsync(new NavConvOrder { CustomerId = "C1", ProductName = "P1" });

            var customers = await DbAccess.FromSql<NavConvCustomer>("SELECT * FROM NavConvCustomers")
                .Include(c => c.Orders)
                .ToListAsync();

            var customer = Assert.Single(customers);
            Assert.NotNull(customer.Orders);
            var order = Assert.Single(customer.Orders);
            Assert.Equal("C1", order.CustomerId);
            Assert.Equal("P1", order.ProductName);
        }

        [Fact]
        public async Task Include_OneToOne_无全局转换器_引用导航正常()
        {
            // 对照：不注册全局转换器，1:1 引用导航正常装配
            await DbAccess.Set<NavConvCustomer>().InsertAsync(new NavConvCustomer { Id = "C1", Name = "Alice" });
            await DbAccess.Set<NavConvOrder>().InsertAsync(new NavConvOrder { CustomerId = "C1", ProductName = "P1" });

            var orders = await DbAccess.FromSql<NavConvOrder>("SELECT * FROM NavConvOrders")
                .Include(o => o.Customer)
                .ToListAsync();

            var order = Assert.Single(orders);
            Assert.NotNull(order.Customer);
            Assert.Equal("C1", order.Customer.Id);
            Assert.Equal("Alice", order.Customer.Name);
        }

        #endregion
    }
}
