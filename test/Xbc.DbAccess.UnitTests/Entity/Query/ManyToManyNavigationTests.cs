using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 用户↔角色多对多关系的验证测试：框架无原生多对多形态（元数据层仅 1:1/1:N），
    /// 经中间表实体组合（User → List&lt;UserRole&gt; → Role）即可完整支持——
    /// 读侧经 Include().ThenInclude() 两跳装配，写侧经中间表 EntitySet 显式维护（父实体插入回填中间表外键）；
    /// 直接声明 List&lt;Role&gt;（无中间表外键）在元数据构建期报出清晰配置错误。
    /// </summary>
    public class ManyToManyNavigationTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("MmUsers")]
        public class ManyUser
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int UserId { get; set; }
            public string UserName { get; set; }

            // 1:N — 本方主键 UserId ↔ 中间表外键 UserId（约定推断为 ManyUserId 不符，需显式指定）
            [Navigation(OtherKey = "UserId")]
            public List<ManyUserRole> UserRoles { get; set; }
        }

        [XbcDbEntity.Table("MmRoles")]
        public class ManyRole
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int RoleId { get; set; }
            public string RoleName { get; set; }

            // 反向 1:N — 本方主键 RoleId ↔ 中间表外键 RoleId
            [Navigation(OtherKey = "RoleId")]
            public List<ManyUserRole> UserRoles { get; set; }
        }

        /// <summary>
        /// 中间表实体：承载多对多关联，两端外键各自挂 1:1 引用导航（约定推断 "{导航属性名}Id" 均命中）。
        /// </summary>
        [XbcDbEntity.Table("MmUserRoles")]
        public class ManyUserRole
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int UserRoleId { get; set; }
            public int UserId { get; set; }
            public int RoleId { get; set; }
            public DateTime AssignedAt { get; set; }

            // 1:1 — 中间表外键 RoleId → ManyRole.RoleId（约定推断命中）
            [Navigation]
            public ManyRole Role { get; set; }

            // 1:1 — 中间表外键 UserId → ManyUser.UserId（约定推断命中）
            [Navigation]
            public ManyUser User { get; set; }
        }

        /// <summary>
        /// 直连多对多实体：试图跳过中间表直接声明 List&lt;Role&gt;，
        /// 对方实体无 "{本方类型名}Id" 外键，用于验证元数据构建期报出清晰配置错误（而非静默装配）。
        /// </summary>
        [XbcDbEntity.Table("MmDirectUsers")]
        public class ManyDirectUser
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int UserId { get; set; }
            public string UserName { get; set; }

            [Navigation]
            public List<ManyDirectRole> Roles { get; set; }
        }

        [XbcDbEntity.Table("MmDirectRoles")]
        public class ManyDirectRole
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int RoleId { get; set; }
            public string RoleName { get; set; }
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE MmUsers (
                    UserId INTEGER PRIMARY KEY AUTOINCREMENT,
                    UserName TEXT NOT NULL
                );
                CREATE TABLE MmRoles (
                    RoleId INTEGER PRIMARY KEY AUTOINCREMENT,
                    RoleName TEXT NOT NULL
                );
                CREATE TABLE MmUserRoles (
                    UserRoleId INTEGER PRIMARY KEY AUTOINCREMENT,
                    UserId INTEGER NOT NULL,
                    RoleId INTEGER NOT NULL,
                    AssignedAt TEXT NOT NULL
                );
                CREATE TABLE MmDirectUsers (
                    UserId INTEGER PRIMARY KEY AUTOINCREMENT,
                    UserName TEXT NOT NULL
                );
                CREATE TABLE MmDirectRoles (
                    RoleId INTEGER PRIMARY KEY AUTOINCREMENT,
                    RoleName TEXT NOT NULL
                );

                INSERT INTO MmUsers (UserName) VALUES ('张三');
                INSERT INTO MmUsers (UserName) VALUES ('李四');
                INSERT INTO MmUsers (UserName) VALUES ('王五');
                INSERT INTO MmRoles (RoleName) VALUES ('Admin');
                INSERT INTO MmRoles (RoleName) VALUES ('Editor');
                INSERT INTO MmRoles (RoleName) VALUES ('Viewer');
                INSERT INTO MmUserRoles (UserId, RoleId, AssignedAt) VALUES (1, 1, '2024-01-01');
                INSERT INTO MmUserRoles (UserId, RoleId, AssignedAt) VALUES (1, 2, '2024-01-02');
                INSERT INTO MmUserRoles (UserId, RoleId, AssignedAt) VALUES (2, 2, '2024-01-03');
                INSERT INTO MmUserRoles (UserId, RoleId, AssignedAt) VALUES (2, 3, '2024-01-04');
            ");
        }

        #region 读侧：经中间表两跳装配

        [Fact]
        public async Task Include_ThenInclude_Forward_UserAssemblesRoles()
        {
            // 正向：用户 → List<UserRole> → Role，两跳装配出用户的角色集合
            var users = await DbAccess.FromSql<ManyUser>("SELECT * FROM MmUsers")
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .ToListAsync();

            Assert.Equal(3, users.Count);

            // 张三：Admin + Editor（经中间表两行）
            var zhangsan = users.First(u => u.UserId == 1);
            Assert.Equal(2, zhangsan.UserRoles.Count);
            Assert.Equal(new[] { "Admin", "Editor" },
                zhangsan.UserRoles.Select(ur => ur.Role.RoleName).OrderBy(n => n).ToList());
            // 中间表行自身正确装配：外键指回本方用户，1:1 引用挂上角色实体
            Assert.All(zhangsan.UserRoles, ur =>
            {
                Assert.Equal(zhangsan.UserId, ur.UserId);
                Assert.NotNull(ur.Role);
                Assert.Equal(ur.RoleId, ur.Role.RoleId);
            });

            // 李四：Editor + Viewer
            var lisi = users.First(u => u.UserId == 2);
            Assert.Equal(2, lisi.UserRoles.Count);
            Assert.Equal(new[] { "Editor", "Viewer" },
                lisi.UserRoles.Select(ur => ur.Role.RoleName).OrderBy(n => n).ToList());

            // 王五无任何关联行：1:N 装配空列表而非 null
            var wangwu = users.First(u => u.UserId == 3);
            Assert.NotNull(wangwu.UserRoles);
            Assert.Empty(wangwu.UserRoles);
        }

        [Fact]
        public async Task Include_ThenInclude_Reverse_RoleAssemblesUsers()
        {
            // 反向：角色 → List<UserRole> → User，验证同一中间表支撑两个方向的装配
            var roles = await DbAccess.FromSql<ManyRole>("SELECT * FROM MmRoles")
                .Include(r => r.UserRoles)
                .ThenInclude(ur => ur.User)
                .ToListAsync();

            Assert.Equal(3, roles.Count);

            // Admin 只有张三
            var admin = roles.First(r => r.RoleName == "Admin");
            Assert.Single(admin.UserRoles);
            Assert.Equal("张三", admin.UserRoles[0].User.UserName);

            // Editor 被张三与李四共有（多对多的核心特征：一端多行经中间表汇聚）
            var editor = roles.First(r => r.RoleName == "Editor");
            Assert.Equal(2, editor.UserRoles.Count);
            Assert.Equal(new[] { "张三", "李四" },
                editor.UserRoles.Select(ur => ur.User.UserName).OrderBy(n => n, StringComparer.Ordinal).ToList());

            // Viewer 只有李四
            var viewer = roles.First(r => r.RoleName == "Viewer");
            Assert.Single(viewer.UserRoles);
            Assert.Equal("李四", viewer.UserRoles[0].User.UserName);
        }

        [Fact]
        public async Task Include_IdentitySemantics_SharedWithinHop_DistinctAcrossHops()
        {
            // 同一查询执行内的同一导航跳：对方实体单批次物化一次，引用同一行的多条中间表装配记录
            // 共享同一 Role 实例（共享角色 Editor 在张三与李四的中间表行上指向同一实例）
            var users = await DbAccess.FromSql<ManyUser>("SELECT * FROM MmUsers")
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .ToListAsync();

            var editorOnZhangsan = users.First(u => u.UserId == 1).UserRoles.Single(ur => ur.RoleId == 2).Role;
            var editorOnLisi = users.First(u => u.UserId == 2).UserRoles.Single(ur => ur.RoleId == 2).Role;

            Assert.Same(editorOnZhangsan, editorOnLisi);
            Assert.Equal("Editor", editorOnZhangsan.RoleName);

            // 跨导航跳（根查询与中间表回引查询是两次独立物化）：同一数据库行是不同对象实例，比较须按键值
            var usersWithBackref = await DbAccess.FromSql<ManyUser>("SELECT * FROM MmUsers")
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.User)
                .ToListAsync();

            var rootZhangsan = usersWithBackref.First(u => u.UserId == 1);
            var junctionUser = rootZhangsan.UserRoles.First().User;

            Assert.NotSame(rootZhangsan, junctionUser);
            Assert.Equal(rootZhangsan.UserId, junctionUser.UserId);
            Assert.Equal(rootZhangsan.UserName, junctionUser.UserName);
        }

        #endregion

        #region 写侧：经中间表实体显式维护

        [Fact]
        public async Task WritePath_InsertJunctionRows_ThenQueryAssembles()
        {
            // 写路径 1：用户与角色各自插入（自增主键回填），中间表关联行经 EntitySet<ManyUserRole> 显式插入
            var userSet = new EntitySet<ManyUser>(DbAccess);
            var junctionSet = new EntitySet<ManyUserRole>(DbAccess);

            var user = new ManyUser { UserName = "赵六" };
            await userSet.InsertAsync(user);
            Assert.True(user.UserId > 0);

            // 复用种子角色（RoleId 1=Admin、3=Viewer）
            await junctionSet.InsertAsync(new ManyUserRole { UserId = user.UserId, RoleId = 1, AssignedAt = new DateTime(2026, 1, 15, 10, 30, 0) });
            await junctionSet.InsertAsync(new ManyUserRole { UserId = user.UserId, RoleId = 3, AssignedAt = new DateTime(2026, 1, 16, 11, 0, 0) });

            var loaded = await DbAccess.FromSql<ManyUser>("SELECT * FROM MmUsers WHERE UserName = @n", new { n = "赵六" })
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync();

            Assert.NotNull(loaded);
            Assert.Equal(2, loaded.UserRoles.Count);
            Assert.Equal(new[] { "Admin", "Viewer" },
                loaded.UserRoles.Select(ur => ur.Role.RoleName).OrderBy(n => n).ToList());
        }

        [Fact]
        public async Task WritePath_ParentInsertBackfillsJunctionForeignKey_ThenInsertRange()
        {
            // 写路径 2：父实体插入时 1:N 外键同步把中间表外键（OtherKey 列 UserId）回填为父主键，
            // 中间表对象再批量入库——先造中间表对象（只填 RoleId）、再由插入顺序完成关联
            var user = new ManyUser
            {
                UserName = "钱七",
                UserRoles = new List<ManyUserRole>
                {
                    new ManyUserRole { RoleId = 2, AssignedAt = new DateTime(2026, 2, 1, 8, 0, 0) },
                    new ManyUserRole { RoleId = 3, AssignedAt = new DateTime(2026, 2, 2, 9, 0, 0) },
                }
            };
            await new EntitySet<ManyUser>(DbAccess).InsertAsync(user);

            Assert.True(user.UserId > 0);
            Assert.All(user.UserRoles, ur => Assert.Equal(user.UserId, ur.UserId));

            await new EntitySet<ManyUserRole>(DbAccess).InsertRangeAsync(user.UserRoles);

            var loaded = await DbAccess.FromSql<ManyUser>("SELECT * FROM MmUsers WHERE UserName = @n", new { n = "钱七" })
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync();

            Assert.NotNull(loaded);
            Assert.Equal(2, loaded.UserRoles.Count);
            Assert.Equal(new[] { "Editor", "Viewer" },
                loaded.UserRoles.Select(ur => ur.Role.RoleName).OrderBy(n => n).ToList());
        }

        [Fact]
        public async Task WritePath_DeleteJunctionRow_RemovesAssociation()
        {
            // 撤销授权：删除中间表关联行后重新装配，用户不再持有该角色
            var junctionSet = new EntitySet<ManyUserRole>(DbAccess);
            var deleted = await junctionSet.DeleteAsync(ur => ur.UserId == 1 && ur.RoleId == 2);
            Assert.Equal(1, deleted);

            var loaded = await DbAccess.FromSql<ManyUser>("SELECT * FROM MmUsers WHERE UserId = 1")
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync();

            Assert.NotNull(loaded);
            Assert.Single(loaded.UserRoles);
            Assert.Equal("Admin", loaded.UserRoles[0].Role.RoleName);
        }

        #endregion

        #region 直连声明（无中间表）不受支持

        [Fact]
        public void DirectCollectionNavigation_WithoutJunctionForeignKey_Throws()
        {
            // 跳过中间表直接声明 List<Role>：对方实体无 "ManyDirectUserId" 外键，
            // 元数据构建期即报清晰配置错误（约定推断与显式指定都无从建立关联），而非静默装配出错误结果
            var ex = Assert.Throws<InvalidOperationException>(
                () => DbAccess.FromSql<ManyDirectUser>("SELECT * FROM MmDirectUsers").Include(u => u.Roles));

            Assert.Contains("未找到", ex.Message);
            Assert.Contains("ManyDirectUserId", ex.Message);
        }

        #endregion
    }
}
