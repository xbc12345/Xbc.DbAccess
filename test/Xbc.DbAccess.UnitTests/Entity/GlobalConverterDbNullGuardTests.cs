using System.Data.Common;
using Moq;
using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 全局转换器（DbValueConverterRegistry）from 侧 DBNull 直达语义回归测试。
    /// <para>语义：非可空值类型列的 DBNull 处理策略解析为 ProviderException（EntityMapperCore.ResolveDbNullHandling），
    /// 该策略本意是不调用 IsDBNull（省去逐行预检开销，对齐 Dapper/EF Core）；全局转换器列经 GetValue 读取
    ///（<c>(TProperty)globalConverter.Invoke(reader.GetValue(i))</c>），提供程序不会抛错，数据库 NULL 原样进入
    /// 转换器委托，由转换器实现决定处置（映射哨兵值或抛业务异常），注册表不做 DBNull 转换（与列级转换器一致）。</para>
    /// <para>未守卫的委托实现收到 DBNull 后拆箱抛 InvalidCastException（拆箱失败，无属性定位），这是使用转换器
    /// 的固有代价；可空值类型与引用类型列解析为 SkipAssignment，DBNull 在赋值分派处被守卫，不进转换器。</para>
    /// <para>对照：StringValueConverter 基类在 ConvertFrom 显式处理 null/DBNull（映射 null 不抛）；引用类型列经 SkipAssignment 守卫 DBNull 不进转换器。</para>
    /// <para>全局转换器为进程级静态状态，本类挂入 DbValueConverterRegistrySerial 串行集合并在测试前后注销，避免污染其他测试。</para>
    /// </summary>
    [Collection("DbValueConverterRegistrySerial")]
    public class GlobalConverterDbNullGuardTests : IDisposable
    {
        #region 测试实体与转换器

        public class ConvAmountRow
        {
            public int Amount { get; set; }
        }

        public class ConvTextRow
        {
            public string Remark { get; set; }
        }

        /// <summary>继承 StringValueConverter 的合法全局转换器（恒等映射），基类显式处理 DBNull。</summary>
        public class GuardedTextConverter : Xbc.DbAccess.Entity.StringValueConverter
        {
            protected override string ConvertToCore(string value) => value;

            protected override string ConvertFromCore(string value) => value;
        }

        #endregion

        public GlobalConverterDbNullGuardTests()
        {
            // 串行集合内先行清理，避免前序测试残留
            DbValueConverterRegistry.Unregister<int>();
            DbValueConverterRegistry.Unregister<string>();
        }

        public void Dispose()
        {
            // 兜底注销，避免污染其他测试类（如 ColumnMetadataTests 读取全局转换器）
            DbValueConverterRegistry.Unregister<int>();
            DbValueConverterRegistry.Unregister<string>();
        }

        [Fact]
        public async Task MapListAsync_非可空值类型列收到DBNull_DbNull原样进入转换器委托()
        {
            object receivedFromConverter = null;
            Func<object, int> convertFrom = dbValue =>
            {
                receivedFromConverter = dbValue;
                return (int)dbValue; // 未守卫拆箱：DBNull 直达委托即抛拆箱异常
            };
            Func<int, object> convertTo = value => value;
            DbValueConverterRegistry.Register(convertFrom, convertTo);
            try
            {
                // ProviderException 不预检 NULL（不调用 IsDBNull）：DBNull 原样进入委托，
                // 未守卫实现拆箱失败，处置责任在转换器实现（映射哨兵值或抛业务异常）
                var exception = await Assert.ThrowsAsync<InvalidCastException>(
                    () => EntityMapper<ConvAmountRow>.MapListAsync(CreateSingleColumnReader("Amount", typeof(int), DBNull.Value)));

                // 证据：DBNull 已进入 from 转换器委托（注册表不做转换），异常为拆箱产物而非框架预检产物
                Assert.Same(DBNull.Value, receivedFromConverter);
                Assert.DoesNotContain("Amount", exception.Message);
            }
            finally
            {
                DbValueConverterRegistry.Unregister<int>();
            }
        }

        [Fact]
        public async Task MapListAsync_非可空值类型列收到DBNull_转换器自行处置语义生效()
        {
            Func<object, int> convertFrom = dbValue => dbValue == DBNull.Value ? 0 : (int)dbValue;
            Func<int, object> convertTo = value => value;
            DbValueConverterRegistry.Register(convertFrom, convertTo);
            try
            {
                // 转换器自行处置 DBNull（映射哨兵值 0）：属性值由转换器决定，框架不干预
                var rows = await EntityMapper<ConvAmountRow>.MapListAsync(CreateSingleColumnReader("Amount", typeof(int), DBNull.Value));

                Assert.Equal(0, Assert.Single(rows).Amount);
            }
            finally
            {
                DbValueConverterRegistry.Unregister<int>();
            }
        }

        [Fact]
        public void StringValueConverter子类_ConvertFrom收到DBNull_显式守卫返回null()
        {
            // 对照：StringValueConverter 基类显式处理 null/DBNull（映射 null 不抛），守卫在基类实现内；
            var guarded = new GuardedTextConverter();

            Assert.Null(Record.Exception(() => guarded.ConvertFrom(DBNull.Value)));
            Assert.Null(guarded.ConvertFrom(DBNull.Value));
        }

        [Fact]
        public async Task MapListAsync_引用类型列收到DBNull_SkipAssignment守卫DBNull不进转换器()
        {
            // 引用类型列的 DBNull 处理解析为 SkipAssignment（NULL 是合法值），DBNull 不进入转换器——
            // 该守卫场景仅命中非可空值类型列（其 ProviderException 策略不做 IsDBNull 检查）
            DbValueConverterRegistry.Register<string>(new GuardedTextConverter());
            try
            {
                var rows = await EntityMapper<ConvTextRow>.MapListAsync(CreateSingleColumnReader("Remark", typeof(string), DBNull.Value));

                var row = Assert.Single(rows);
                Assert.Null(row.Remark);
            }
            finally
            {
                DbValueConverterRegistry.Unregister<string>();
            }
        }

        /// <summary>
        /// 创建单列数据读取器，列值可为 DBNull（模拟数据库 NULL）。
        /// </summary>
        private static DbDataReader CreateSingleColumnReader(string columnName, Type fieldType, object value)
        {
            var mockReader = new Mock<DbDataReader>();
            mockReader.Setup(r => r.FieldCount).Returns(1);
            mockReader.Setup(r => r.GetName(0)).Returns(columnName);
            mockReader.Setup(r => r.GetFieldType(0)).Returns(fieldType);
            mockReader.SetupSequence(r => r.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
            mockReader.Setup(r => r.IsDBNull(0)).Returns(value == DBNull.Value);
            mockReader.Setup(r => r.GetValue(0)).Returns(value);
            return mockReader.Object;
        }
    }
}
