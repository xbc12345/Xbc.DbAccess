using System.Data.Common;
using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 用户事务内实体操作序列（SQLite 真库集成测试）：混合操作序列提交持久化、事务回滚丢弃全部写入（含令牌换发的内存态语义）、
    /// 带内置事务的实体操作在用户事务内失败时经保存点回滚且外层事务存活可继续提交。
    /// </summary>
    public class EntitySetTransactionSequenceTests : EntityTestBase
    {
        #region 测试实体

        [XbcDbEntity.Table("TxnUsers")]
        public class UserEntity
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; } = string.Empty;
            public int Age { get; set; }

            [XbcDbEntity.Column(IsConcurrencyToken = true)]
            public byte[] RowVersion { get; set; } = Array.Empty<byte>();
        }

        #endregion

        protected override async Task InitializeDatabaseAsync()
        {
            await DbAccess.ExecuteNonQueryAsync(@"
                CREATE TABLE TxnUsers (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Age INTEGER NOT NULL,
                    RowVersion BLOB NOT NULL
                );
            ");
        }

        #region 提交：混合序列全部持久化

        [Fact]
        public async Task Transaction_Commit_PersistsMixedEntitySequence()
        {
            var set = DbAccess.Set<UserEntity>();
            var e1 = new UserEntity { Name = "A", Age = 1 };
            var e2 = new UserEntity { Name = "B", Age = 2 };

            using (var transaction = await DbAccess.BeginTransactionAsync())
            {
                await set.InsertAsync(e1);// 自增回填 + 初始令牌（自增取回的内置事务在用户事务内嵌套为保存点）
                await set.InsertAsync(e2);

                e1.Age = 99;
                await set.UpdateAsync(e1);// 换发新令牌

                await set.DeleteAsync(e2);

                transaction.Commit();
            }

            Assert.Equal(1L, await DbAccess.ExecuteScalarAsync("SELECT COUNT(*) FROM TxnUsers"));
            var row = await LoadUserAsync(e1.Id);
            Assert.Equal(99, row.Age);
            Assert.Equal(e1.RowVersion, row.RowVersion);// 提交后内存令牌与库一致
            Assert.Null(await FindUserAsync(e2.Id));
        }

        #endregion

        #region 回滚：Dispose 未提交丢弃全部写入

        [Fact]
        public async Task Transaction_Rollback_DiscardsWrites_TokenStaleFalseConflict()
        {
            var set = DbAccess.Set<UserEntity>();
            var e1 = new UserEntity { Name = "A", Age = 1 };
            await set.InsertAsync(e1);
            var originalToken = e1.RowVersion;

            using (var transaction = await DbAccess.BeginTransactionAsync())
            {
                e1.Age = 99;
                await set.UpdateAsync(e1);// 事务内更新成功：库内换发、实体回填新令牌
                await set.InsertAsync(new UserEntity { Name = "B", Age = 2 });
                // 不提交，Dispose 自动回滚
            }

            // 库回滚到原始状态
            Assert.Equal(1L, await DbAccess.ExecuteScalarAsync("SELECT COUNT(*) FROM TxnUsers"));
            var row = await LoadUserAsync(e1.Id);
            Assert.Equal(1, row.Age);
            Assert.Equal(originalToken, row.RowVersion);

            // 实体仍持有已回填的新令牌（用户事务回滚不回收内存态）：后续实体版更新误报并发冲突，应丢弃或重新加载实体（文档钉住）
            e1.Age = 42;
            await Assert.ThrowsAsync<DbConcurrencyException>(() => set.UpdateAsync(e1));
        }

        #endregion

        #region 嵌套保存点：内置事务操作在外层事务内失败

        [Fact]
        public async Task Transaction_BatchUpdateConflict_SavepointRollback_OuterSurvives()
        {
            var set = DbAccess.Set<UserEntity>();
            var e1 = new UserEntity { Name = "A", Age = 1 };
            var e2 = new UserEntity { Name = "B", Age = 2 };
            await set.InsertAsync(e1);
            await set.InsertAsync(e2);
            var e2OriginalToken = e2.RowVersion;

            // e1 的过期副本构造冲突源（另一副本并发修改换发令牌）
            var e1Stale = await LoadUserAsync(e1.Id);
            var e1Other = await LoadUserAsync(e1.Id);
            await set.UpdateAsync(e1Other);

            var e2Fresh = await LoadUserAsync(e2.Id);
            e2Fresh.Age = 22;

            using (var transaction = await DbAccess.BeginTransactionAsync())
            {
                var p3 = new UserEntity { Name = "P3", Age = 3 };
                await set.InsertAsync(p3);// 批量更新之前的操作

                try
                {
                    // 多实体更新带内置事务：用户事务内嵌套为保存点子事务；e2Fresh 先成功、e1Stale 冲突抛出
                    await set.UpdateRangeAsync(new[] { e2Fresh, e1Stale });
                }
                catch (DbConcurrencyException)
                {
                    // 内置事务已回滚到保存点，外层事务存活可继续
                }

                var p4 = new UserEntity { Name = "P4", Age = 4 };
                await set.InsertAsync(p4);// 批量更新之后的操作
                transaction.Commit();
            }

            // 外层提交：p3/p4 保留，批量更新整体（含批内已成功的 e2Fresh）随保存点回滚
            Assert.Equal(4L, await DbAccess.ExecuteScalarAsync("SELECT COUNT(*) FROM TxnUsers"));// e1/e2/p3/p4
            var row2 = await LoadUserAsync(e2.Id);
            Assert.Equal(2, row2.Age);// e2 的批内成功更新已随保存点回滚
            Assert.Equal(e2OriginalToken, row2.RowVersion);
            Assert.Equal(e2OriginalToken, e2Fresh.RowVersion);// 内存令牌由 UpdateRangeAsync 失败路径恢复
        }

        [Fact]
        public async Task Transaction_IdentityBatchMidFailure_SavepointRollback_OuterSurvives()
        {
            var set = DbAccess.Set<UserEntity>();
            var early = new UserEntity { Name = "Early", Age = 1 };
            await set.InsertAsync(early);

            using (var transaction = await DbAccess.BeginTransactionAsync())
            {
                var u1 = new UserEntity { Name = "U1", Age = 1 };
                var u2 = new UserEntity { Name = "U2", Age = 2 };
                var bad = new UserEntity { Name = null, Age = 3 };// Name 为 NOT NULL 列，该行插入必失败
                var u4 = new UserEntity { Name = "U4", Age = 4 };

                // 多行自增批量走逐条内置事务，用户事务内嵌套为保存点；坏行失败时已成功的前行随保存点回滚
                await Assert.ThrowsAnyAsync<DbException>(
                    () => set.InsertRangeAsync(new[] { u1, u2, bad, u4 }));

                var late = new UserEntity { Name = "Late", Age = 5 };
                await set.InsertAsync(late);// 外层事务存活可继续
                transaction.Commit();
            }

            Assert.Equal(2L, await DbAccess.ExecuteScalarAsync("SELECT COUNT(*) FROM TxnUsers"));// early + late，整批丢弃
        }

        #endregion

        #region 辅助

        private async Task<UserEntity> LoadUserAsync(int id)
        {
            var rows = await DbAccess.FromSql<UserEntity>("SELECT * FROM TxnUsers WHERE Id = @id", new { id }).ToListAsync();
            return Assert.Single(rows);
        }

        private async Task<UserEntity?> FindUserAsync(int id)
        {
            var rows = await DbAccess.FromSql<UserEntity>("SELECT * FROM TxnUsers WHERE Id = @id", new { id }).ToListAsync();
            return rows.Count == 0 ? null : Assert.Single(rows);
        }

        #endregion
    }
}
