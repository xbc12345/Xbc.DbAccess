using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 自引用 1:N 树形结构（组织架构/菜单树/类目树）的真实执行装配测试：
    /// 同一实体同时挂子节点集合（自引用 1:N，显式 OtherKey）与父节点引用（自引用 1:1，显式两端键），
    /// 验证 Include 正向逐层装配、ThenInclude 嵌套下钻、反向 Parent 装配与祖先链回溯；
    /// 自引用 1:N 的约定误配拦截由 EntityMetadataCacheTests 覆盖，此处验证合法配置的真实查询行为。
    /// </summary>
    public class NavigationSelfReferenceTreeTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("TreeMenus")]
        public class TreeMenu
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int MenuId { get; set; }
            public int? ParentMenuId { get; set; }
            public string MenuName { get; set; }

            // 自引用 1:N 子节点集合：本方主键 MenuId ↔ 子节点外键 ParentMenuId
            // （1:N 约定推断 OtherKey 为 "TreeMenuId" 不符，需显式指定）
            [Navigation(OtherKey = "ParentMenuId")]
            public List<TreeMenu> Children { get; set; }

            // 自引用 1:1 父节点引用：本方外键 ParentMenuId → 对方主键 MenuId
            // （1:1 约定推断 ThisKey 为 "ParentId" 不符，需显式指定两端键）
            [Navigation(ThisKey = "ParentMenuId", OtherKey = "MenuId")]
            public TreeMenu Parent { get; set; }
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE TreeMenus (
                    MenuId INTEGER PRIMARY KEY AUTOINCREMENT,
                    ParentMenuId INTEGER,
                    MenuName TEXT NOT NULL
                );

                -- 两级树：系统管理(1) → 用户管理(2)/角色管理(3)，用户管理(2) → 新增用户(4)/删除用户(5)；首页(6) 独立无子
                INSERT INTO TreeMenus (ParentMenuId, MenuName) VALUES (NULL, '系统管理');
                INSERT INTO TreeMenus (ParentMenuId, MenuName) VALUES (1, '用户管理');
                INSERT INTO TreeMenus (ParentMenuId, MenuName) VALUES (1, '角色管理');
                INSERT INTO TreeMenus (ParentMenuId, MenuName) VALUES (2, '新增用户');
                INSERT INTO TreeMenus (ParentMenuId, MenuName) VALUES (2, '删除用户');
                INSERT INTO TreeMenus (ParentMenuId, MenuName) VALUES (NULL, '首页');
            ");
        }

        [Fact]
        public async Task Include_Children_AssemblesDirectChildrenPerNode()
        {
            // 正向：每个节点的 Children 装配自己的直接子节点（根节点外键为 null 不参与子查询分组）
            var menus = await DbAccess.FromSql<TreeMenu>("SELECT * FROM TreeMenus")
                .Include(m => m.Children)
                .ToListAsync();

            Assert.Equal(6, menus.Count);

            var root = menus.Single(m => m.MenuId == 1);
            Assert.Equal(new[] { 2, 3 }, root.Children.Select(c => c.MenuId).OrderBy(id => id).ToList());

            var userManagement = menus.Single(m => m.MenuId == 2);
            Assert.Equal(new[] { 4, 5 }, userManagement.Children.Select(c => c.MenuId).OrderBy(id => id).ToList());

            // 叶子节点与独立节点：装配空列表而非 null
            Assert.All(new[] { 3, 4, 5, 6 }, id =>
            {
                var menu = menus.Single(m => m.MenuId == id);
                Assert.NotNull(menu.Children);
                Assert.Empty(menu.Children);
            });
        }

        [Fact]
        public async Task Include_ThenInclude_ChildrenThenChildren_AssemblesGrandchildren()
        {
            // 嵌套下钻：Include(Children).ThenInclude(c => c.Children) 两跳装配出孙子节点
            // （ThenInclude 的 selector 参数经协变解包为集合元素类型，自引用集合可链自身）
            var menus = await DbAccess.FromSql<TreeMenu>("SELECT * FROM TreeMenus")
                .Include(m => m.Children)
                .ThenInclude(c => c.Children)
                .ToListAsync();

            var root = menus.Single(m => m.MenuId == 1);

            // 直接子节点装配正确
            Assert.Equal(2, root.Children.Count);

            // 孙子节点挂在用户管理(2) 下
            var userManagement = root.Children.Single(c => c.MenuId == 2);
            Assert.Equal(new[] { 4, 5 }, userManagement.Children.Select(c => c.MenuId).OrderBy(id => id).ToList());

            // 角色管理(3) 无子节点
            Assert.Empty(root.Children.Single(c => c.MenuId == 3).Children);
        }

        [Fact]
        public async Task Include_Parent_AssemblesReverseReference()
        {
            // 反向：非根节点装配出父节点引用，根节点外键为 null 保持 null
            var menus = await DbAccess.FromSql<TreeMenu>("SELECT * FROM TreeMenus")
                .Include(m => m.Parent)
                .ToListAsync();

            Assert.Equal(6, menus.Count);

            var newUsers = menus.Single(m => m.MenuId == 4);
            Assert.NotNull(newUsers.Parent);
            Assert.Equal(2, newUsers.Parent.MenuId);
            Assert.Equal("用户管理", newUsers.Parent.MenuName);

            // 根节点与独立节点：父引用保持 null
            Assert.Null(menus.Single(m => m.MenuId == 1).Parent);
            Assert.Null(menus.Single(m => m.MenuId == 6).Parent);
        }

        [Fact]
        public async Task Include_Parent_ThenInclude_Parent_TracesAncestorChain()
        {
            // 祖先链回溯：Include(Parent).ThenInclude(p => p.Parent) 装配出祖父节点
            var menus = await DbAccess.FromSql<TreeMenu>("SELECT * FROM TreeMenus")
                .Include(m => m.Parent)
                .ThenInclude(p => p.Parent)
                .ToListAsync();

            var deleteUsers = menus.Single(m => m.MenuId == 5);

            // 删除用户(5) → 用户管理(2) → 系统管理(1)
            Assert.NotNull(deleteUsers.Parent);
            Assert.Equal(2, deleteUsers.Parent.MenuId);
            Assert.NotNull(deleteUsers.Parent.Parent);
            Assert.Equal(1, deleteUsers.Parent.Parent.MenuId);
            Assert.Equal("系统管理", deleteUsers.Parent.Parent.MenuName);
        }
    }
}
