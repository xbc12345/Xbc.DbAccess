using System.Data.Common;
using System.Diagnostics.Metrics;
using Xbc.DbAccess.Diagnostics;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Diagnostics
{
    /// <summary>
    /// DbAccessMetrics 指标记录的维度语义验证（error.type 仅失败时携带），经 MeterListener 直接采集 instrument 测量，
    /// 以唯一 operation/provider 标记过滤本次断言的测量，不受并行测试的真实 SQL 执行干扰。
    /// </summary>
    public class DbAccessMetricsRecordTests : IDisposable
    {
        private readonly object syncRoot = new object();
        private readonly List<(double Value, KeyValuePair<string, object?>[] Tags)> measurements
            = new List<(double Value, KeyValuePair<string, object?>[] Tags)>();
        private readonly MeterListener listener;

        public DbAccessMetricsRecordTests()
        {
            listener = new MeterListener();
            listener.InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name != DbAccessMetrics.MeterName)
                    return;

                if (instrument.Name == DbAccessMetrics.SqlDurationMetricName
                    || instrument.Name == DbAccessMetrics.ConnectionAcquireMetricName)
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<double>((_, measurement, tags, _) =>
            {
                lock (syncRoot)
                    measurements.Add((measurement, tags.ToArray()));
            });
            listener.Start();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            listener.Dispose();
        }

        [Fact]
        public void SQL执行指标_成功不携带errorType_失败携带异常类型名()
        {
            const string operationTag = "RecordTests_维度验证";
            var errorType = typeof(InvalidOperationException).FullName;

            DbAccessMetrics.RecordSqlExecution("SqlClient", operationTag, null, 0.5);
            DbAccessMetrics.RecordSqlExecution("SqlClient", operationTag, new InvalidOperationException(), 1.5);

            var matched = measurements.Where(m => Tag(m.Tags, "operation") == operationTag).ToList();

            Assert.Equal(2, matched.Count);
            Assert.Equal(0.5, matched[0].Value);
            Assert.Null(Tag(matched[0].Tags, "error.type"));
            Assert.Equal(1.5, matched[1].Value);
            Assert.Equal(errorType, Tag(matched[1].Tags, "error.type"));
        }

        [Fact]
        public void 连接获取指标_成功不携带errorType_失败携带异常类型名()
        {
            var errorType = typeof(InvalidOperationException).FullName;

            DbAccessMetrics.RecordConnectionAcquire("RecordTests_acquire", null, 0.1);
            DbAccessMetrics.RecordConnectionAcquire("RecordTests_acquire", new InvalidOperationException(), 2.0);

            var matched = measurements.Where(m => Tag(m.Tags, "provider") == "RecordTests_acquire").ToList();

            Assert.Equal(2, matched.Count);
            Assert.Equal(0.1, matched[0].Value);
            Assert.Null(Tag(matched[0].Tags, "error.type"));
            Assert.Equal(2.0, matched[1].Value);
            Assert.Equal(errorType, Tag(matched[1].Tags, "error.type"));
        }

        /// <summary>读取测量上的 tag 值，不存在该 tag 时返回 null。</summary>
        private static string? Tag(KeyValuePair<string, object?>[] tags, string key)
        {
            foreach (var tag in tags)
            {
                if (tag.Key == key)
                    return tag.Value as string;
            }

            return null;
        }
    }
}
