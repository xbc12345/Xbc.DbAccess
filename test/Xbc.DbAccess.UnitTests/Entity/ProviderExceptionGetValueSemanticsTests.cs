using Moq;
using System.Data.Common;
using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// ProviderException 策略下 GetValue 系读取路径（列级转换器/通用兜底）的 NULL 语义回归测试。
    /// <para>语义：ProviderException 本意是不调用 IsDBNull（省去逐行预检开销，对齐 Dapper/EF Core），
    /// 框架不做 NULL 预检。转换器列经 GetValue 读取，数据库 NULL 原样进入转换器委托，由转换器实现决定
    /// 处置（映射哨兵值或抛业务异常；未守卫实现拆箱抛 InvalidCastException，这是使用转换器的固有代价）；
    /// 通用兜底路径由 ChangeType 抛框架 InvalidCastException（「无法将 DBNull 转换为类型」）。</para>
    /// <para>全局转换器路径的同款语义由 GlobalConverterDbNullGuardTests 覆盖；类型化 getter 路径
    ///（强类型直读/EnumAsString/JSON）由提供程序原生抛，不在本类范围。</para>
    /// </summary>
    public class ProviderExceptionGetValueSemanticsTests
    {
        #region 测试实体与转换器

        public class ConvIntRow
        {
            [XbcDbEntity.Column(ConverterType = typeof(RecordingIntConverter))]
            public int Amount { get; set; }
        }

        public class ConvUnsafeIntRow
        {
            [XbcDbEntity.Column(ConverterType = typeof(UnsafeIntConverter))]
            public int Amount { get; set; }
        }

        public class ConvTimeRow
        {
            public DateTimeOffset Created { get; set; }
        }

        /// <summary>列级转换器（记录型）：处置 DBNull 映射哨兵值 0，其余值原样拆箱，记录最近一次收到的输入。</summary>
        public class RecordingIntConverter : XbcDbEntity.IDbValueConverter<int>
        {
            public static object LastDbValue;

            public int ConvertFrom(object dbValue)
            {
                LastDbValue = dbValue;
                return dbValue == DBNull.Value ? 0 : (int)dbValue;
            }

            public object ConvertTo(int value) => value;
        }

        /// <summary>列级转换器：未守卫实现（ConvertFrom 直接拆箱），收到 DBNull 即抛拆箱异常。</summary>
        public class UnsafeIntConverter : XbcDbEntity.IDbValueConverter<int>
        {
            public int ConvertFrom(object dbValue) => (int)dbValue;

            public object ConvertTo(int value) => value;
        }

        #endregion

        [Fact]
        public async Task MapListAsync_列级转换器列收到DBNull_DbNull原样进入转换器且由其处置()
        {
            // ProviderException 不预检 NULL（不调用 IsDBNull）：DBNull 直达转换器，哨兵映射由转换器决定
            var rows = await EntityMapper<ConvIntRow>.MapListAsync(CreateSingleColumnReader("Amount", typeof(int), DBNull.Value));

            Assert.Same(DBNull.Value, RecordingIntConverter.LastDbValue);
            Assert.Equal(0, Assert.Single(rows).Amount);
        }

        [Fact]
        public async Task MapListAsync_列级转换器未守卫收到DBNull_拆箱抛InvalidCastException()
        {
            // 未守卫实现的固有代价：拆箱失败，异常为拆箱产物而非框架预检产物（消息无属性定位）
            var exception = await Assert.ThrowsAsync<InvalidCastException>(
                () => EntityMapper<ConvUnsafeIntRow>.MapListAsync(CreateSingleColumnReader("Amount", typeof(int), DBNull.Value)));

            Assert.DoesNotContain("Amount", exception.Message);
        }

        [Fact]
        public async Task MapListAsync_通用兜底列收到DBNull_ChangeType抛InvalidCastException()
        {
            // DateTimeOffset 无专用 DbDataReader 读取方法，落通用转换兜底路径；
            // 读取通道自身失败形态由 ChangeType 兑现（框架 InvalidCastException，非 IsDBNull 预检）
            var exception = await Assert.ThrowsAsync<InvalidCastException>(
                () => EntityMapper<ConvTimeRow>.MapListAsync(CreateSingleColumnReader("Created", typeof(DateTimeOffset), DBNull.Value)));

            Assert.Contains("DBNull", exception.Message);
        }

        [Fact]
        public async Task MapListAsync_列级转换器非空值_转换器正常应用()
        {
            // 对照：非 NULL 值正常经列级转换器读取，NULL 直达语义不误伤常规读取
            var rows = await EntityMapper<ConvIntRow>.MapListAsync(CreateSingleColumnReader("Amount", typeof(int), 42));

            var row = Assert.Single(rows);
            Assert.Equal(42, row.Amount);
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
