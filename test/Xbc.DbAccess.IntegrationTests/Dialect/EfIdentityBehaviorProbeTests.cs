using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using Xunit.Abstractions;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using TableAttribute = Xbc.DbAccess.Entity.TableAttribute;
using PrimaryKeyAttribute = Xbc.DbAccess.Entity.PrimaryKeyAttribute;
using ColumnAttribute = Xbc.DbAccess.Entity.ColumnAttribute;

namespace Xbc.DbAccess.IntegrationTests.Dialect
{
    /// <summary>
    /// EF Core 探测实体（[PrimaryKey(IsIdentity)] 供 DdlGenerator 建表，int 主键对 EF 亦约定 ValueGeneratedOnAdd），
    /// 同一实体供 EF SaveChanges 与 Xbc 建表 DDL 共用。
    /// </summary>
    [Table("EfProbeIdentity")]
    internal sealed class EfProbeEntity
    {
        [PrimaryKey(IsIdentity = true)]
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }

    /// <summary>
    /// 非主键 identity 的 Update 探测实体：Id 为显式赋值主键（EF 显式 ValueGeneratedNever），
    /// Seq 的 DDL 为普通列、EF 模型侧 ValueGeneratedOnAdd（identity 语义）。
    /// <para>DDL 不落真 identity（SQL Server/MySQL 一表仅允许一个 identity 列），探测关注的是 EF 客户端对「修改非主键 identity 列」的处理。</para>
    /// </summary>
    [Table("EfProbeSeqUpdate")]
    internal sealed class EfProbeSeqEntity
    {
        [PrimaryKey]
        public int Id { get; set; }

        public int Seq { get; set; }

        public string Name { get; set; } = "";
    }

    /// <summary>
    /// EF Core 对「自增列」的行为探测：以 DbCommandInterceptor 捕获 SaveChanges 生成的 SQL 并真实执行。
    /// <para>插入语义两条——默认值（CLR 0）由数据库生成并回填；显式非默认值要么原样入库、要么抛异常，绝不静默覆盖。</para>
    /// <para>更新语义两条——主键 identity 修改被客户端拒绝（key 不可变）；非主键 identity 修改进 UPDATE SET（AfterSaveBehavior 默认放行）。</para>
    /// <para>表结构由基类经 <see cref="Infrastructure.DdlGenerator"/> 统一建删（各方言自增语义与 EF 的 ValueGeneratedOnAdd 对齐），
    /// 连接串复用 <see cref="RealDbProbe"/>，方言不可用时自动跳过。</para>
    /// </summary>
    public abstract class EfIdentityBehaviorProbeTestBase : RealDbTestBase
    {
        private readonly ITestOutputHelper output;

        protected EfIdentityBehaviorProbeTestBase(RealDbDialect dialect, ITestOutputHelper output)
            : base(dialect)
        {
            this.output = output;
        }

        // 建表交给基类生命周期（每用例 DROP IF EXISTS + CREATE），实体表名经 [Table] 特性声明
        protected override Type[] EntityTypes => new[] { typeof(EfProbeEntity), typeof(EfProbeSeqEntity) };

        /// <summary>探测专用 EF 上下文：按方言挂载 provider，SQL 命令全部记录进列表。</summary>
        private sealed class ProbeDbContext : DbContext
        {
            private readonly RealDbDialect dialect;
            private readonly string connectionString;
            private readonly List<string> commands;

            public ProbeDbContext(RealDbDialect dialect, string connectionString, List<string> commands)
            {
                this.dialect = dialect;
                this.connectionString = connectionString;
                this.commands = commands;
            }

            public DbSet<EfProbeEntity> Rows => Set<EfProbeEntity>();

            // 表名与 DdlGenerator 生成的 [Table] 名一致；列名与属性名一致。
            // 非主键 identity 探测：Seq 的 DDL 为普通列（方言一表一 identity 的限制），EF 模型侧显式标记 ValueGeneratedOnAdd 以获得 identity 语义
            protected override void OnModelCreating(ModelBuilder modelBuilder)
            {
                modelBuilder.Entity<EfProbeEntity>().ToTable("EfProbeIdentity");
                modelBuilder.Entity<EfProbeSeqEntity>(b =>
                {
                    b.ToTable("EfProbeSeqUpdate");
                    b.Property(e => e.Id).ValueGeneratedNever();// int 主键默认约定为 ValueGeneratedOnAdd，显式改为客户端赋值
                    b.Property(e => e.Seq).ValueGeneratedOnAdd();
                });
            }

            protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            {
                optionsBuilder.AddInterceptors(new CommandCaptureInterceptor(commands));
                switch (dialect)
                {
                    case RealDbDialect.SqlServer:
                        optionsBuilder.UseSqlServer(connectionString);
                        break;
                    case RealDbDialect.MySql:
                        optionsBuilder.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString));
                        break;
                    case RealDbDialect.PgSql:
                        optionsBuilder.UseNpgsql(connectionString);
                        break;
                    case RealDbDialect.Oracle:
                        optionsBuilder.UseOracle(connectionString);
                        break;
                    case RealDbDialect.Sqlite:
                        optionsBuilder.UseSqlite(connectionString);
                        break;
                }
            }
        }

        private sealed class CommandCaptureInterceptor : DbCommandInterceptor
        {
            private readonly List<string> commands;

            public CommandCaptureInterceptor(List<string> commands)
            {
                this.commands = commands;
            }

            // 在命令执行时机捕获（CommandCreated 时 CommandText 尚未赋值），只记录 INSERT/UPDATE 排除建表 DDL 噪声；
            // 用 Contains 匹配：SQL Server 等方言的批处理文本带 SET NOCOUNT ON 等前缀，语句不在开头
            private void Record(DbCommand command)
            {
                var text = command.CommandText;
                if (text.Contains("INSERT", StringComparison.OrdinalIgnoreCase) || text.Contains("UPDATE", StringComparison.OrdinalIgnoreCase))
                {
                    commands.Add(text);
                }
            }

            public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
            {
                Record(command);
                return base.ReaderExecuted(command, eventData, result);
            }

            public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
            {
                Record(command);
                return base.NonQueryExecuted(command, eventData, result);
            }

            public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
            {
                Record(command);
                return base.ScalarExecuted(command, eventData, result);
            }
        }

        private ProbeDbContext CreateContext(List<string> commands)
        {
            return new ProbeDbContext(Dialect, ConnectionString, commands);
        }

        /// <summary>对照场景：自增列默认值（CLR 0），EF 交由数据库生成并回填。</summary>
        [SkippableFact]
        public void Default_value_is_generated_and_backfilled()
        {
            SkipIfDialectUnavailable();

            var commands = new List<string>();
            using (var context = CreateContext(commands))
            {
                var entity = new EfProbeEntity { Name = "default" };
                context.Rows.Add(entity);
                context.SaveChanges();

                output.WriteLine($"[默认值 Id=0] 生成 SQL：{(commands.Count > 0 ? commands[0] : "(无)")}");
                output.WriteLine($"[默认值 Id=0] 生成回填结果：Id = {entity.Id}");
                Assert.True(entity.Id > 0, $"自增列默认值应由数据库生成并回填，实际 Id = {entity.Id}。SQL：{(commands.Count > 0 ? commands[0] : "(无)")}");
            }
        }

        /// <summary>
        /// 核心场景：自增列显式赋非默认值（Id=100）。
        /// 行为随方言不同（入库成功 / 数据库报错），唯一不允许的结果是「无异常且值被替换」——静默覆盖。
        /// </summary>
        [SkippableFact]
        public void Explicit_value_is_honored_or_throws_never_silently_overwritten()
        {
            SkipIfDialectUnavailable();

            var commands = new List<string>();
            var sqlText = "(无)";
            Exception? thrown = null;
            int idAfter = -1;
            using (var context = CreateContext(commands))
            {
                var entity = new EfProbeEntity { Id = 100, Name = "explicit" };
                context.Rows.Add(entity);
                try
                {
                    context.SaveChanges();
                    idAfter = entity.Id;
                }
                catch (Exception ex)
                {
                    thrown = ex;
                }
            }

            if (commands.Count > 0)
            {
                sqlText = commands[0];
            }
            output.WriteLine($"[显式值 Id=100] 生成 SQL：{sqlText}");
            output.WriteLine(thrown != null
                ? $"[显式值 Id=100] 抛出异常：{thrown.GetType().Name}: {thrown.Message}"
                : $"[显式值 Id=100] 插入成功，实体 Id = {idAfter}");

            // 核心断言：EF 绝不静默覆盖显式赋值——要么值入库、要么抛异常
            Assert.True(thrown != null || idAfter == 100,
                $"EF 静默覆盖了显式赋值：插入无异常但实体 Id = {idAfter}（期望 100）。SQL：{sqlText}");
        }

        /// <summary>追问场景：显式值入库成功后，AUTO_INCREMENT/序列是否推进（MySQL 特有关注点，其余方言输出观察值）。</summary>
        [SkippableFact]
        public void Explicit_value_then_default_value_sequence_behavior()
        {
            SkipIfDialectUnavailable();

            using (var context = CreateContext(new List<string>()))
            {
                // 先插显式值 100
                var explicitEntity = new EfProbeEntity { Id = 100, Name = "explicit" };
                context.Rows.Add(explicitEntity);
                try
                {
                    context.SaveChanges();
                    output.WriteLine($"[显式值 100 后接默认值] 显式值插入成功，Id = {explicitEntity.Id}");
                }
                catch (Exception ex)
                {
                    // 显式值被数据库拒绝的方言：本场景退化为纯默认值序列观察
                    output.WriteLine($"[显式值 100 后接默认值] 显式值被数据库拒绝：{ex.GetType().Name}: {ex.Message}");
                    context.ChangeTracker.Clear();
                }

                // 再插默认值，观察生成值（MySQL 预期从 101 起推进；其他方言输出实际值供观察）
                var defaultEntity = new EfProbeEntity { Name = "after-explicit" };
                context.Rows.Add(defaultEntity);
                context.SaveChanges();
                output.WriteLine($"[显式值 100 后接默认值] 默认值生成的 Id = {defaultEntity.Id}");
                Assert.True(defaultEntity.Id > 0, $"默认值应生成回填，实际 Id = {defaultEntity.Id}");
            }
        }

        /// <summary>
        /// Update 探测（主键 identity）：变更追踪下修改主键 identity 列，验证 EF 的 key 不可变语义——
        /// 客户端拒绝（无 SQL 发出）还是生成 UPDATE 交由数据库拒绝。
        /// </summary>
        [SkippableFact]
        public void Update_primary_key_identity_behavior()
        {
            SkipIfDialectUnavailable();

            using (var context = CreateContext(new List<string>()))
            {
                context.Rows.Add(new EfProbeEntity { Name = "origin" });
                context.SaveChanges();
            }

            var commands = new List<string>();
            using (var context = CreateContext(commands))
            {
                var found = context.Rows.First(e => e.Name == "origin");
                found.Id = 999;
                Exception? thrown = null;
                try
                {
                    context.SaveChanges();
                }
                catch (Exception ex)
                {
                    thrown = ex;
                }

                output.WriteLine(thrown != null
                    ? $"[Update 主键 identity 修改] 抛出异常：{thrown.GetType().Name}: {thrown.Message}"
                    : "[Update 主键 identity 修改] 成功执行（主键已改为 999）");
                output.WriteLine(commands.Count > 0
                    ? $"[Update 主键 identity 修改] 生成 SQL：{string.Join(" ｜ ", commands)}"
                    : "[Update 主键 identity 修改] 未生成任何 UPDATE 语句");
            }
        }

        /// <summary>
        /// Update 探测（非主键 identity，EF 模型侧 ValueGeneratedOnAdd）：变更追踪下修改该列——是否进 UPDATE SET、
        /// 客户端是否拒绝（对照我们框架 Update 恒排除自增列的语义）。
        /// </summary>
        [SkippableFact]
        public void Update_nonkey_identity_column_behavior()
        {
            SkipIfDialectUnavailable();

            var commands = new List<string>();
            Exception? thrown = null;
            int seqAfter = -1;
            using (var context = CreateContext(commands))
            {
                // 插入显式值（Id 显式赋值主键恒进 INSERT；Seq 显式非默认值同样进 INSERT 列清单）
                context.Set<EfProbeSeqEntity>().Add(new EfProbeSeqEntity { Id = 1, Seq = 5, Name = "origin" });
                try
                {
                    context.SaveChanges();
                }
                catch (Exception ex)
                {
                    thrown = ex;
                    context.ChangeTracker.Clear();
                }

                if (thrown == null)
                {
                    // 变更追踪下修改非主键 identity 列
                    var found = context.Set<EfProbeSeqEntity>().First(e => e.Name == "origin");
                    found.Seq = 777;
                    try
                    {
                        context.SaveChanges();

                        // 回读确认落库（独立上下文避免受变更追踪影响）
                        using (var verifyContext = CreateContext(new List<string>()))
                        {
                            seqAfter = verifyContext.Set<EfProbeSeqEntity>().First(e => e.Name == "origin").Seq;
                        }
                    }
                    catch (Exception ex)
                    {
                        thrown = ex;
                    }
                }
            }

            output.WriteLine(thrown != null
                ? $"[Update 非主键 identity 修改] 抛出异常：{thrown.GetType().Name}: {thrown.Message}"
                : $"[Update 非主键 identity 修改] 成功执行，回读 Seq = {seqAfter}");
            output.WriteLine(commands.Count > 0
                ? $"[Update 非主键 identity 修改] 生成 SQL：{string.Join(" ｜ ", commands)}"
                : "[Update 非主键 identity 修改] 未生成任何 SQL");

            // 插入与更新均无异常时，修改值应已落库（EF 不静默丢弃对非主键 identity 列的修改）
            if (thrown == null)
            {
                Assert.Equal(777, seqAfter);
            }
        }
    }

    /// <summary>SQL Server 方言的 EF 探测用例（int 主键 → IDENTITY，预期显式值报数据库错误）。</summary>
    public sealed class EfIdentityBehaviorProbeSqlServerTests : EfIdentityBehaviorProbeTestBase
    {
        public EfIdentityBehaviorProbeSqlServerTests(ITestOutputHelper output)
            : base(RealDbDialect.SqlServer, output)
        {
        }
    }

    /// <summary>MySQL 方言的 EF 探测用例（int 主键 → AUTO_INCREMENT，预期显式值原样入库且计数器推进）。</summary>
    public sealed class EfIdentityBehaviorProbeMySqlTests : EfIdentityBehaviorProbeTestBase
    {
        public EfIdentityBehaviorProbeMySqlTests(ITestOutputHelper output)
            : base(RealDbDialect.MySql, output)
        {
        }
    }

    /// <summary>PostgreSQL 方言的 EF 探测用例（int 主键 → GENERATED BY DEFAULT AS IDENTITY，预期显式值原样入库）。</summary>
    public sealed class EfIdentityBehaviorProbePgSqlTests : EfIdentityBehaviorProbeTestBase
    {
        public EfIdentityBehaviorProbePgSqlTests(ITestOutputHelper output)
            : base(RealDbDialect.PgSql, output)
        {
        }
    }

    /// <summary>SQLite 方言的 EF 探测用例（int 主键 → INTEGER PRIMARY KEY AUTOINCREMENT，预期显式值原样入库）。</summary>
    public sealed class EfIdentityBehaviorProbeSqliteTests : EfIdentityBehaviorProbeTestBase
    {
        public EfIdentityBehaviorProbeSqliteTests(ITestOutputHelper output)
            : base(RealDbDialect.Sqlite, output)
        {
        }
    }

    /// <summary>Oracle 方言的 EF 探测用例（int 主键 → IDENTITY 列，显式值行为以真实执行结果为准）。</summary>
    public sealed class EfIdentityBehaviorProbeOracleTests : EfIdentityBehaviorProbeTestBase
    {
        public EfIdentityBehaviorProbeOracleTests(ITestOutputHelper output)
            : base(RealDbDialect.Oracle, output)
        {
        }
    }
}
