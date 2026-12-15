using BenchmarkDotNet.Attributes;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Xbc.DbAccess;
using Xbc.DbAccess.Sqlite;

namespace Xbc.DbAccess.Benchmarks
{
    /// <summary>
    /// 批量逐条插入的参数策略基准（SQLite 内存库，整轮事务）：对比「每行新建参数对象（Clear + AddRange 整体重绑）」
    /// 与「复用参数对象（行间仅改 Value + 方言值归一化）」的耗时与 GC 分配，为租约/模板路线提供决策数据。
    /// <para>隔离变量：同一连接、同一 SQL、同一数据，仅参数处理策略不同；INSERT 无自增取回，直达驱动执行；
    /// 内存库消除文件 IO 噪音，事务包裹与生产批量路径形态一致（避免逐行自动提交的 fsync 底噪）。</para>
    /// <para>11 列含 1 列 DateTimeOffset，触发方言值归一化（SQLite 的 DateTimeOffset → UTC 文本）的真实路径。</para>
    /// </summary>
    [MemoryDiagnoser]
    public class InsertParameterStrategyBenchmarks
    {
        private const int ColumnCount = 11;

        private static readonly string[] ColumnNames = Enumerable.Range(0, ColumnCount).Select(i => $"c{i}").ToArray();

        private IDbParameterBuilder builder;
        private SqliteConnection connection;
        private object[][] rows;
        private string sql;

        /// <summary>每操作插入行数。</summary>
        [Params(10_000, 50_000)]
        public int Rows;

        [GlobalSetup]
        public void Setup()
        {
            builder = SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:").Create().ProviderFactory.ParameterBuilder;
            connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();

            using (var createCommand = connection.CreateCommand())
            {
                createCommand.CommandText = "CREATE TABLE BenchRows (c0 TEXT, c1 INTEGER, c2 REAL, c3 TEXT, c4 INTEGER, c5 TEXT, c6 REAL, c7 INTEGER, c8 TEXT, c9 INTEGER, c10 TEXT)";
                createCommand.ExecuteNonQuery();
            }

            var baseTime = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
            rows = new object[Rows][];
            for (int i = 0; i < Rows; i++)
            {
                rows[i] = new object[]
                {
                    $"name_{i}", (long)i, i * 0.5, $"text_{i % 100}", i % 1000,
                    $"category_{i % 50}", i * 1.25, i % 7, $"desc_{i}", i % 100,
                    baseTime.AddSeconds(i)
                };
            }

            var columnList = string.Join(", ", ColumnNames);
            var parameterList = string.Join(", ", ColumnNames.Select(n => "@" + n));
            sql = $"INSERT INTO BenchRows ({columnList}) VALUES ({parameterList})";
        }

        [GlobalCleanup]
        public void Cleanup()
        {
            connection?.Dispose();
        }

        private SqliteCommand command;
        private SqliteTransaction transaction;

        [IterationSetup]
        public void IterationSetup()
        {
            transaction = connection.BeginTransaction();
            command = new SqliteCommand(sql, connection) { Transaction = transaction };
        }

        [IterationCleanup]
        public void IterationCleanup()
        {
            transaction?.Commit();
            // 先清空参数集合解除参数归属，复用的参数对象才能在下一迭代再次提交（与租约 Dispose 语义一致）
            command?.Parameters.Clear();
            command?.Dispose();
            transaction = null;
            command = null;

            // 清空本轮数据，保持各迭代表规模一致
            using (var deleteCommand = connection.CreateCommand())
            {
                deleteCommand.CommandText = "DELETE FROM BenchRows";
                deleteCommand.ExecuteNonQuery();
            }
        }

        /// <summary>策略一（现状）：每行新建参数对象，Clear + AddRange 整体重绑（值走完整创建链，含方言归一化）。</summary>
        [Benchmark(Baseline = true, Description = "每行新建参数（Clear+AddRange）")]
        public void EveryRowNewParameters()
        {
            var builder = this.builder;
            var names = ColumnNames;
            var rows = this.rows;
            var command = this.command;
            int count = names.Length;

            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                var parameters = new DbParameter[count];
                for (int c = 0; c < count; c++)
                {
                    parameters[c] = builder.CreateParameter(names[c], row[c]);
                }

                command.Parameters.Clear();
                command.Parameters.AddRange(parameters);
                command.ExecuteNonQuery();
            }
        }

        /// <summary>策略二（对照组）：复用参数对象，首行建参并绑定（摊薄至每行可忽略），行间仅改 Value（显式走方言归一化，模拟租约值拷贝稳态）。</summary>
        [Benchmark(Description = "复用参数（行间仅改Value）")]
        public void ReuseParameters()
        {
            var builder = this.builder;
            var names = ColumnNames;
            var rows = this.rows;
            var command = this.command;
            int count = names.Length;

            // 首行建参并绑定，模拟租约首行 AddRange 后命令参数集合跨行持有所属
            var parameters = new DbParameter[count];
            for (int c = 0; c < count; c++)
            {
                parameters[c] = builder.CreateParameter(names[c], rows[0][c]);
            }

            command.Parameters.Clear();
            command.Parameters.AddRange(parameters);
            command.ExecuteNonQuery();

            for (int i = 1; i < rows.Length; i++)
            {
                var row = rows[i];
                for (int c = 0; c < count; c++)
                {
                    parameters[c].Value = builder.NormalizeDbValue(row[c]);
                }

                command.ExecuteNonQuery();
            }
        }
    }
}
