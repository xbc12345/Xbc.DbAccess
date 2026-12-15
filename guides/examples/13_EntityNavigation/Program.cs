using System.IO;
using Xbc.DbAccess;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.Sqlite;

namespace EntityNavigationExample
{
    /// <summary>
    /// 13 实体导航关系使用示例
    /// 演示实体导航关系的声明与使用（SQLite 单库自包含，可直接运行）：
    /// 1:N / 1:1 基础装配、多对多（中间表组合）、自引用树、共享主键 1:1、
    /// Distinct / 分页窗口 + Include 组合、主从单据全流程剧本。
    /// </summary>
    class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("=== 实体导航关系使用示例 ===\n");

            var dbFileName = $"entitynavigation_sqlite_{Guid.NewGuid():N}.db";
            try
            {
                var factory = SqliteAccessFactory.CreateSqliteFactory(options =>
                {
                    options.ConnectionString = $"Data Source={dbFileName}";
                });

                using var db = factory.Create();

                await InitializeDatabaseAsync(db);

                await RunBasicNavigationDemoAsync(db);
                await RunManyToManyDemoAsync(db);
                await RunSelfReferenceTreeDemoAsync(db);
                await RunSharedPrimaryKeyDemoAsync(db);
                await RunCombinationDemoAsync(db);
                await RunMasterDetailScenarioAsync(db);

                Console.WriteLine("\n所有示例完成!");
            }
            finally
            {
                if (File.Exists(dbFileName))
                {
                    File.Delete(dbFileName);
                }
            }
        }

        static async Task InitializeDatabaseAsync(IDbAccess db)
        {
            Section("初始化：建库建表 + 种子数据");

            await db.ExecuteNonQueryAsync(@"
                CREATE TABLE IF NOT EXISTS Orders (
                    OrderId INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderNo TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS OrderItems (
                    OrderItemId INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderId INTEGER NOT NULL,
                    ProductName TEXT NOT NULL,
                    Price REAL NOT NULL
                );
                CREATE TABLE IF NOT EXISTS Members (
                    UserId INTEGER PRIMARY KEY AUTOINCREMENT,
                    UserName TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS RoleDefs (
                    RoleId INTEGER PRIMARY KEY AUTOINCREMENT,
                    RoleName TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS UserRoles (
                    UserRoleId INTEGER PRIMARY KEY AUTOINCREMENT,
                    UserId INTEGER NOT NULL,
                    RoleId INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS MenuNodes (
                    MenuId INTEGER PRIMARY KEY AUTOINCREMENT,
                    ParentMenuId INTEGER,
                    MenuName TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS OrderHeads (
                    HeadId INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderNo TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS OrderBodies (
                    HeadId INTEGER PRIMARY KEY,
                    Amount REAL NOT NULL
                );

                INSERT INTO Orders (OrderNo) VALUES ('SO-001');
                INSERT INTO Orders (OrderNo) VALUES ('SO-002');
                INSERT INTO Orders (OrderNo) VALUES ('SO-003');
                INSERT INTO OrderItems (OrderId, ProductName, Price) VALUES (1, '键盘', 199.00);
                INSERT INTO OrderItems (OrderId, ProductName, Price) VALUES (1, '鼠标', 99.00);
                INSERT INTO OrderItems (OrderId, ProductName, Price) VALUES (2, '显示器', 1299.00);

                INSERT INTO Members (UserName) VALUES ('张三');
                INSERT INTO Members (UserName) VALUES ('李四');
                INSERT INTO Members (UserName) VALUES ('王五');
                INSERT INTO RoleDefs (RoleName) VALUES ('Admin');
                INSERT INTO RoleDefs (RoleName) VALUES ('Editor');
                INSERT INTO RoleDefs (RoleName) VALUES ('Viewer');
                INSERT INTO UserRoles (UserId, RoleId) VALUES (1, 1);
                INSERT INTO UserRoles (UserId, RoleId) VALUES (1, 2);
                INSERT INTO UserRoles (UserId, RoleId) VALUES (2, 2);
                INSERT INTO UserRoles (UserId, RoleId) VALUES (2, 3);

                INSERT INTO MenuNodes (ParentMenuId, MenuName) VALUES (NULL, '系统管理');
                INSERT INTO MenuNodes (ParentMenuId, MenuName) VALUES (1, '用户管理');
                INSERT INTO MenuNodes (ParentMenuId, MenuName) VALUES (1, '角色管理');
                INSERT INTO MenuNodes (ParentMenuId, MenuName) VALUES (2, '新增用户');
                INSERT INTO MenuNodes (ParentMenuId, MenuName) VALUES (2, '删除用户');
                INSERT INTO MenuNodes (ParentMenuId, MenuName) VALUES (NULL, '首页');

                INSERT INTO OrderHeads (OrderNo) VALUES ('SH-001');
                INSERT INTO OrderHeads (OrderNo) VALUES ('SH-002');
                INSERT INTO OrderBodies (HeadId, Amount) VALUES (1, 298.00);
            ");

            Console.WriteLine("已创建 8 张表并写入种子数据（订单/明细、成员/角色/关联、菜单树、主单/体表）");
        }

        #region 示例 1：1:N 与 1:1 基础装配

        static async Task RunBasicNavigationDemoAsync(IDbAccess db)
        {
            Section("示例 1：1:N 集合导航（Include 装配订单明细）");

            // Include 使用分裂查询：先执行用户 SQL 取根实体，再按根主键 IN 查对方表装配，不改写主 SQL
            var orders = await db.FromSql<Order>("SELECT * FROM Orders")
                .Include(o => o.Items)
                .ToListAsync();

            foreach (var order in orders)
            {
                // 无明细的订单装配为空列表（而非 null），遍历前无需判空
                var names = order.Items.Count > 0
                    ? string.Join("、", order.Items.Select(i => $"{i.ProductName}({i.Price:0.00})"))
                    : "(无明细)";
                Console.WriteLine($"订单 {order.OrderNo}：{order.Items.Count} 条明细 → {names}");
            }
        }

        #endregion

        #region 示例 2：多对多（用户 ↔ 角色，经中间表组合）

        static async Task RunManyToManyDemoAsync(IDbAccess db)
        {
            Section("示例 2：多对多 —— 框架无原生多对多形态，经中间表实体组合（AppUser → List<AppUserRole> → AppRole）");

            // 2.1 读：Include(UserRoles).ThenInclude(Role) 两跳装配出用户的角色集合
            Console.WriteLine("\n[2.1] 读侧：两跳装配");
            var members = await db.FromSql<AppUser>("SELECT * FROM Members")
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .ToListAsync();

            foreach (var member in members)
            {
                var roles = member.UserRoles.Count > 0
                    ? string.Join("、", member.UserRoles.Select(ur => ur.Role.RoleName))
                    : "(无角色)";
                Console.WriteLine($"{member.UserName}：{roles}");
            }

            // 2.2 写：新用户挂 RoleId 预设好的关联对象，插入用户时 1:N 外键同步自动回填中间表外键（UserId），
            //         中间表行再经 EntitySet 批量入库（框架不做级联写入，关联行由业务显式管理）
            Console.WriteLine("\n[2.2] 写侧：插入用户 → 外键自动回填 → 关联行入库");
            var newMember = new AppUser
            {
                UserName = "赵六",
                UserRoles = new List<AppUserRole>
                {
                    new AppUserRole { RoleId = 1 },
                    new AppUserRole { RoleId = 3 },
                }
            };
            await db.Set<AppUser>().InsertAsync(newMember);
            Console.WriteLine($"插入后自增 UserId = {newMember.UserId}，中间表外键已回填：{string.Join(", ", newMember.UserRoles.Select(ur => ur.UserId))}");

            await db.Set<AppUserRole>().InsertRangeAsync(newMember.UserRoles);
            var zhaoLiu = await db.FromSql<AppUser>("SELECT * FROM Members WHERE UserName = @n", new { n = "赵六" })
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync();
            Console.WriteLine($"赵六的角色：{string.Join("、", zhaoLiu.UserRoles.Select(ur => ur.Role.RoleName))}");

            // 2.3 撤销授权：删除中间表关联行后重新装配
            Console.WriteLine("\n[2.3] 撤销授权：条件删除中间表行");
            var revoked = await db.Set<AppUserRole>().DeleteAsync(ur => ur.UserId == newMember.UserId && ur.RoleId == 1);
            Console.WriteLine($"删除关联行数 = {revoked}，撤销后角色：{string.Join("、", (await db.FromSql<AppUser>("SELECT * FROM Members WHERE UserId = @id", new { id = newMember.UserId }).Include(u => u.UserRoles).ThenInclude(ur => ur.Role).FirstOrDefaultAsync()).UserRoles.Select(ur => ur.Role.RoleName))}");

            // 2.4 直连声明（跳过中间表）在元数据构建期即报清晰错误，不会静默装配出错误结果
            Console.WriteLine("\n[2.4] 反面教材：跳过中间表直接声明 List<AppRole> 会得到构建期报错");
            try
            {
                _ = db.FromSql<DirectUser>("SELECT * FROM Members").Include(u => u.Roles).ToListAsync();
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine($"InvalidOperationException：{ex.Message}");
            }
        }

        #endregion

        #region 示例 3：自引用树（菜单树）

        static async Task RunSelfReferenceTreeDemoAsync(IDbAccess db)
        {
            Section("示例 3：自引用树 —— 同一实体挂子节点集合（1:N）与父节点引用（1:1）");

            // 正向：Include(Children).ThenInclude(c => c.Children) 两跳装配，树可打印到孙子层；
            // 根节点外键为 null 不参与装配，叶子节点装配空列表（非 null）
            Console.WriteLine("[3.1] 正向：Include(Children).ThenInclude(c => c.Children) 装配整棵树");
            var nodes = await db.FromSql<MenuNode>("SELECT * FROM MenuNodes")
                .Include(n => n.Children)
                .ThenInclude(c => c.Children)
                .ToListAsync();

            foreach (var node in nodes.Where(n => n.ParentMenuId == null))
            {
                Console.WriteLine($"{node.MenuName}");
                foreach (var child in node.Children)
                {
                    Console.WriteLine($"  ├─ {child.MenuName}");
                    foreach (var grandchild in child.Children)
                    {
                        Console.WriteLine($"  │   ├─ {grandchild.MenuName}");
                    }
                }
            }

            // 反向 + 祖先链：Include(Parent).ThenInclude(p => p.Parent) 逐级回溯
            Console.WriteLine("\n[3.2] 反向：Include(Parent).ThenInclude(p => p.Parent) 祖先链回溯");
            var menus = await db.FromSql<MenuNode>("SELECT * FROM MenuNodes")
                .Include(n => n.Parent)
                .ThenInclude(p => p.Parent)
                .ToListAsync();

            var deleteUser = menus.Single(n => n.MenuName == "删除用户");
            Console.WriteLine($"「{deleteUser.MenuName}」 ← 「{deleteUser.Parent.MenuName}」 ← 「{deleteUser.Parent.Parent.MenuName}」");
        }

        #endregion

        #region 示例 4：共享主键 1:1（主键即外键）

        static async Task RunSharedPrimaryKeyDemoAsync(IDbAccess db)
        {
            Section("示例 4：共享主键 1:1 —— 本方主键即对方主键（主单/体表拆分场景）");

            // 共享主键模式必须显式指定两端键（[Navigation(ThisKey = "HeadId", OtherKey = "HeadId")]），
            // 显式 ThisKey 命中本方主键即为共享主键意图信号，元数据构建放行
            var heads = await db.FromSql<OrderHead>("SELECT * FROM OrderHeads")
                .Include(h => h.Body)
                .ToListAsync();

            foreach (var head in heads)
            {
                Console.WriteLine($"主单 {head.OrderNo}：{(head.Body != null ? $"体表金额 {head.Body.Amount:0.00}" : "无体表行（1:1 未命中保持 null）")}");
            }
        }

        #endregion

        #region 示例 5：Distinct / 分页窗口 + Include 组合

        static async Task RunCombinationDemoAsync(IDbAccess db)
        {
            Section("示例 5：查询链点组合 —— Distinct 去重 / Skip-Take 分页 与 Include 混用");

            // 5.1 Distinct + Include：明细 JOIN 使根行重复，先按全部结果列去重、后按去重键装配明细
            Console.WriteLine("[5.1] Distinct + Include（join 查询去重后装载子对象）");
            var joined = await db.FromSql<Order>(
                    "SELECT o.* FROM Orders o INNER JOIN OrderItems i ON i.OrderId = o.OrderId")
                .Distinct()
                .Include(o => o.Items)
                .ToListAsync();
            Console.WriteLine($"JOIN 去重后 {joined.Count} 个订单：{string.Join("、", joined.Select(o => $"{o.OrderNo}({o.Items.Count} 条明细)"))}");

            // 5.2 分页窗口 + Include：窗口截取第 2 页，Include 装配页内订单的明细（两个方向均可混用）
            Console.WriteLine("\n[5.2] OrderBy + Skip/Take + Include（分页列表带子对象）");
            var page = await db.FromSql<Order>("SELECT * FROM Orders")
                .OrderBy(o => o.OrderId)
                .Skip(1)
                .Take(2)
                .Include(o => o.Items)
                .ToListAsync();
            foreach (var order in page)
            {
                Console.WriteLine($"第 2 页订单 {order.OrderNo}：{order.Items.Count} 条明细");
            }
        }

        #endregion

        #region 示例 6：主从单据全流程剧本

        static async Task RunMasterDetailScenarioAsync(IDbAccess db)
        {
            Section("示例 6：主从单据剧本 —— 事务落库 → Include 回查 → 改单 → 撤销明细 → 回滚演示");

            var orderSet = db.Set<Order>();
            var itemSet = db.Set<OrderItem>();

            // 6.1 事务内落库：主表插入（自增回填 + 1:N 外键同步回填明细 OrderId），明细随同一事务入库
            Console.WriteLine("[6.1] 事务内落库主单 + 明细");
            var order = new Order
            {
                OrderNo = "SO-900",
                Items = new List<OrderItem>
                {
                    new OrderItem { ProductName = "键盘", Price = 199.00m },
                    new OrderItem { ProductName = "鼠标", Price = 99.00m },
                }
            };

            using (var transaction = await db.BeginTransactionAsync())
            {
                await orderSet.InsertAsync(order);
                Console.WriteLine($"插入后自增 OrderId = {order.OrderId}，明细外键已回填：{string.Join(", ", order.Items.Select(i => i.OrderId))}");
                await itemSet.InsertRangeAsync(order.Items);
                transaction.Commit();
            }

            // 6.2 Include 回查 → 改单 → 追加明细 → 撤销明细 → 终态回查
            Console.WriteLine("\n[6.2] 改单与撤销明细");
            var loaded = await db.FromSql<Order>("SELECT * FROM Orders WHERE OrderId = @id", new { id = order.OrderId })
                .Include(o => o.Items)
                .FirstOrDefaultAsync();

            loaded.OrderNo = "SO-900-R1";
            await orderSet.UpdateAsync(loaded);
            await itemSet.InsertAsync(new OrderItem { OrderId = loaded.OrderId, ProductName = "耳机", Price = 299.00m });
            var revoked = await itemSet.DeleteAsync(i => i.OrderId == loaded.OrderId && i.ProductName == "键盘");

            var final = await db.FromSql<Order>("SELECT * FROM Orders WHERE OrderId = @id", new { id = loaded.OrderId })
                .Include(o => o.Items)
                .FirstOrDefaultAsync();

            Console.WriteLine($"撤销明细行数 = {revoked}；终态 {final.OrderNo}：{string.Join("、", final.Items.Select(i => $"{i.ProductName}({i.Price:0.00})"))}");

            // 6.3 回滚演示：未提交事务 Dispose 后主从写入全部丢弃
            Console.WriteLine("\n[6.3] 回滚演示：未提交的事务不残留任何写入");
            var rollingBack = new Order
            {
                OrderNo = "SO-ROLLBACK",
                Items = new List<OrderItem> { new OrderItem { ProductName = "待回滚", Price = 1.00m } }
            };
            using (var transaction = await db.BeginTransactionAsync())
            {
                await orderSet.InsertAsync(rollingBack);
                await itemSet.InsertRangeAsync(rollingBack.Items);
                // 不提交，Dispose 即回滚
            }

            var orderCount = await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM Orders");
            Console.WriteLine($"回滚后订单总数仍为 {orderCount}（SO-ROLLBACK 未残留）");
        }

        #endregion

        static void Section(string title)
        {
            Console.WriteLine("\n========================================");
            Console.WriteLine(title);
            Console.WriteLine("========================================");
        }

        #region 示例实体

        /// <summary>订单（主表）：1:N 集合导航指向明细。约定推断 OtherKey 为 "OrderId" 不符时须显式指定。</summary>
        [Table("Orders")]
        public class Order
        {
            [PrimaryKey(IsIdentity = true)]
            public int OrderId { get; set; }

            public string OrderNo { get; set; }

            // 1:N：本方主键 OrderId ↔ 明细外键 OrderId
            [Navigation(OtherKey = "OrderId")]
            public List<OrderItem> Items { get; set; }
        }

        /// <summary>订单明细（从表）：纯映射列，不挂导航。</summary>
        [Table("OrderItems")]
        public class OrderItem
        {
            [PrimaryKey(IsIdentity = true)]
            public int OrderItemId { get; set; }

            public int OrderId { get; set; }
            public string ProductName { get; set; }
            public decimal Price { get; set; }
        }

        /// <summary>用户：多对多的一端，1:N 指向中间表。</summary>
        [Table("Members")]
        public class AppUser
        {
            [PrimaryKey(IsIdentity = true)]
            public int UserId { get; set; }

            public string UserName { get; set; }

            // 1:N：本方主键 UserId ↔ 中间表外键 UserId（约定推断 "AppUserId" 不符，显式指定）
            [Navigation(OtherKey = "UserId")]
            public List<AppUserRole> UserRoles { get; set; }
        }

        /// <summary>角色：多对多的另一端，反向 1:N 指向中间表。</summary>
        [Table("RoleDefs")]
        public class AppRole
        {
            [PrimaryKey(IsIdentity = true)]
            public int RoleId { get; set; }

            public string RoleName { get; set; }

            // 反向 1:N：本方主键 RoleId ↔ 中间表外键 RoleId
            [Navigation(OtherKey = "RoleId")]
            public List<AppUserRole> UserRoles { get; set; }
        }

        /// <summary>
        /// 中间表实体：承载多对多关联，两端外键各自挂 1:1 引用导航（约定推断 "{导航属性名}Id" 均命中）。
        /// 中间表行的插入/删除由业务显式维护（框架不级联写入）。
        /// </summary>
        [Table("UserRoles")]
        public class AppUserRole
        {
            [PrimaryKey(IsIdentity = true)]
            public int UserRoleId { get; set; }

            public int UserId { get; set; }
            public int RoleId { get; set; }

            // 1:1：中间表外键 RoleId → AppRole.RoleId
            [Navigation]
            public AppRole Role { get; set; }

            // 1:1：中间表外键 UserId → AppUser.UserId
            [Navigation]
            public AppUser User { get; set; }
        }

        /// <summary>
        /// 反面教材：跳过中间表直接声明 List&lt;AppRole&gt;。
        /// 对方实体无 "DirectUserId" 外键，元数据构建期抛出清晰配置错误（而非静默装配）。
        /// </summary>
        [Table("Members")]
        public class DirectUser
        {
            [PrimaryKey(IsIdentity = true)]
            public int UserId { get; set; }

            public string UserName { get; set; }

            [Navigation]
            public List<AppRole> Roles { get; set; }
        }

        /// <summary>菜单节点（自引用树）：同一实体挂子节点集合与父节点引用，两端键均须显式指定。</summary>
        [Table("MenuNodes")]
        public class MenuNode
        {
            [PrimaryKey(IsIdentity = true)]
            public int MenuId { get; set; }

            public int? ParentMenuId { get; set; }
            public string MenuName { get; set; }

            // 自引用 1:N：本方主键 MenuId ↔ 子节点外键 ParentMenuId
            [Navigation(OtherKey = "ParentMenuId")]
            public List<MenuNode> Children { get; set; }

            // 自引用 1:1：本方外键 ParentMenuId → 对方主键 MenuId
            [Navigation(ThisKey = "ParentMenuId", OtherKey = "MenuId")]
            public MenuNode Parent { get; set; }
        }

        /// <summary>订单主单：共享主键 1:1 的一端，主键即对方主键。</summary>
        [Table("OrderHeads")]
        public class OrderHead
        {
            [PrimaryKey(IsIdentity = true)]
            public int HeadId { get; set; }

            public string OrderNo { get; set; }

            // 共享主键 1:1：ThisKey 显式命中本方主键即为共享主键意图信号（约定推断 "BodyId" 不符，须显式指定）
            [Navigation(ThisKey = "HeadId", OtherKey = "HeadId")]
            public OrderBody Body { get; set; }
        }

        /// <summary>订单体表：共享主键 1:1 的另一端，主键与主单主键同值、非自增。</summary>
        [Table("OrderBodies")]
        public class OrderBody
        {
            [PrimaryKey]// 共享主键：与主单主键同值，由调用方赋值或同步回填
            public int HeadId { get; set; }

            public decimal Amount { get; set; }

            // 反向共享主键 1:1：本方主键即外键 → 对方主键（约定推断会命中本方主键被拦截，显式指定即意图信号）
            [Navigation(ThisKey = "HeadId", OtherKey = "HeadId")]
            public OrderHead Head { get; set; }
        }

        #endregion
    }
}
