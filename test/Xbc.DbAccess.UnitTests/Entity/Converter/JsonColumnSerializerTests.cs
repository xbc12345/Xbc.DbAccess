using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity.Converter
{
    /// <summary>
    /// JSON 列序列化器的纯单元测试：写路径 PascalCase 往返对称，读路径对属性名大小写不敏感
    /// （兼容外部系统按 camelCase 等惯例写入的 JSON 文本，大小写敏感时会静默映射为 null 属性）。
    /// </summary>
    public class JsonColumnSerializerTests
    {
        public class OrderInfo
        {
            public string OrderNo { get; set; }

            public int Quantity { get; set; }
        }

        [Fact]
        public void Serialize_写路径PascalCase_往返对称()
        {
            var value = new OrderInfo { OrderNo = "A001", Quantity = 3 };

            var json = XbcDbEntity.JsonColumnSerializer.Serialize(value, typeof(OrderInfo));

            Assert.Contains("\"OrderNo\"", json);
            var roundTrip = (OrderInfo)XbcDbEntity.JsonColumnSerializer.Deserialize(json, typeof(OrderInfo));
            Assert.Equal("A001", roundTrip.OrderNo);
            Assert.Equal(3, roundTrip.Quantity);
        }

        [Fact]
        public void Deserialize_camelCase属性名_按名称不区分大小写命中()
        {
            const string json = "{\"orderNo\":\"A001\",\"quantity\":3}";

            var result = (OrderInfo)XbcDbEntity.JsonColumnSerializer.Deserialize(json, typeof(OrderInfo));

            Assert.Equal("A001", result.OrderNo);
            Assert.Equal(3, result.Quantity);
        }

        [Fact]
        public void Deserialize_大小写不匹配的未知属性_忽略不抛()
        {
            // 多余的未知属性（STJ 默认行为）不抛错；已知属性名任意大小写均命中
            const string json = "{\"ORDERNO\":\"A001\",\"extra\":true}";

            var result = (OrderInfo)XbcDbEntity.JsonColumnSerializer.Deserialize(json, typeof(OrderInfo));

            Assert.Equal("A001", result.OrderNo);
        }
    }
}
