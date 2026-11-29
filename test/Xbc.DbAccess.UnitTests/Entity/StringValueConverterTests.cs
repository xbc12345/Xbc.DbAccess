using System.Data.Common;
using Moq;
using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 文本到文本转换器基类（StringValueConverter）的单元测试：
    /// null/DBNull/空串的双向守卫（守卫值不进入转换核心）、哨兵 null 产物放行、往返一致性、
    /// 接口映射（可直接全局注册）、列级构建（写路径经守卫）与读路径（SkipAssignment 拦截 DBNull）。
    /// </summary>
    public class StringValueConverterTests
    {
        #region 测试转换器与实体

        /// <summary>记录核心调用次数的转换器：null/空串守卫值不得到达转换核心。</summary>
        private sealed class CountingConverter : StringValueConverter
        {
            public int ToCoreCalls;
            public int FromCoreCalls;

            protected override string ConvertToCore(string value)
            {
                ToCoreCalls++;
                return "enc:" + value;
            }

            protected override string ConvertFromCore(string value)
            {
                FromCoreCalls++;
                return value.Substring(4);
            }
        }

        /// <summary>哨兵转换器："N/A" 写向映射为 null（非空输入的 null 产物放行）。</summary>
        private sealed class SentinelConverter : StringValueConverter
        {
            protected override string ConvertToCore(string value) => value == "N/A" ? null! : value;

            protected override string ConvertFromCore(string value) => value;
        }

        /// <summary>恒等转换器：往返一致性载体。</summary>
        private sealed class IdentityConverter : StringValueConverter
        {
            protected override string ConvertToCore(string value) => value;

            protected override string ConvertFromCore(string value) => value;
        }

        /// <summary>列级构建与读写路径测试的实体：Token 列挂加前缀转换器。</summary>
        public class GuardedTokenEntity
        {
            public int Id { get; set; }

            [XbcDbEntity.Column(ConverterType = typeof(EncPrefixConverter))]
            public string Token { get; set; }
        }

        /// <summary>Token 列的确定性转换器：写向加前缀、读向剥前缀（元数据缓存共享，须与实例状态无关）。</summary>
        private sealed class EncPrefixConverter : StringValueConverter
        {
            protected override string ConvertToCore(string value) => "enc:" + value;

            protected override string ConvertFromCore(string value) => value.Substring(4);
        }

        /// <summary>
        /// 创建双列（Id int + Token string）的数据读取器，Token 可空。
        /// </summary>
        private static DbDataReader CreateTokenReader(string token)
        {
            var mockReader = new Mock<DbDataReader>();
            mockReader.Setup(r => r.FieldCount).Returns(2);
            mockReader.Setup(r => r.GetName(0)).Returns("Id");
            mockReader.Setup(r => r.GetFieldType(0)).Returns(typeof(int));
            mockReader.Setup(r => r.GetName(1)).Returns("Token");
            mockReader.Setup(r => r.GetFieldType(1)).Returns(typeof(string));
            mockReader.SetupSequence(r => r.ReadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
            mockReader.Setup(r => r.GetInt32(0)).Returns(7);
            mockReader.Setup(r => r.GetValue(0)).Returns(7);
            mockReader.Setup(r => r.IsDBNull(0)).Returns(false);
            mockReader.Setup(r => r.IsDBNull(1)).Returns(token == null);
            if (token != null)
                mockReader.Setup(r => r.GetValue(1)).Returns(token);
            return mockReader.Object;
        }

        #endregion

        #region 守卫语义

        [Fact]
        public void ConvertTo_null_走null通道_不进核心()
        {
            var converter = new CountingConverter();

            Assert.Null(converter.ConvertTo(null));
            Assert.Equal(0, converter.ToCoreCalls);
        }

        [Fact]
        public void ConvertTo_空串_恒空串_不进核心()
        {
            var converter = new CountingConverter();

            Assert.Equal("", converter.ConvertTo(""));
            Assert.Equal(0, converter.ToCoreCalls);
        }

        [Fact]
        public void ConvertTo_非空值_进核心变换()
        {
            var converter = new CountingConverter();

            Assert.Equal("enc:abc", converter.ConvertTo("abc"));
            Assert.Equal(1, converter.ToCoreCalls);
        }

        [Fact]
        public void ConvertFrom_null与DBNull_映射null_不进核心()
        {
            var converter = new CountingConverter();

            Assert.Null(converter.ConvertFrom(null));
            Assert.Null(converter.ConvertFrom(DBNull.Value));
            Assert.Equal(0, converter.FromCoreCalls);
        }

        [Fact]
        public void ConvertFrom_空串_恒空串_不进核心()
        {
            var converter = new CountingConverter();

            Assert.Equal("", converter.ConvertFrom(""));
            Assert.Equal(0, converter.FromCoreCalls);
        }

        [Fact]
        public void ConvertFrom_非空值_进核心变换()
        {
            var converter = new CountingConverter();

            Assert.Equal("abc", converter.ConvertFrom("enc:abc"));
            Assert.Equal(1, converter.FromCoreCalls);
        }

        [Fact]
        public void 哨兵_null产物_双向放行()
        {
            var converter = new SentinelConverter();

            // 写向："N/A" 映射为 null（哨兵语义，该值存储为 NULL）
            Assert.Null(converter.ConvertTo("N/A"));
            // 读向：存储 NULL 直通 null
            Assert.Null(converter.ConvertFrom(null));
        }

        [Fact]
        public void 往返一致_非空值空串与null()
        {
            var converter = new IdentityConverter();

            Assert.Equal("abc", converter.ConvertFrom(converter.ConvertTo("abc")));
            Assert.Equal("", converter.ConvertFrom(converter.ConvertTo("")));
            Assert.Null(converter.ConvertFrom(converter.ConvertTo(null)));
        }

        [Fact]
        public void 实例应实现IDbValueConverter_string_可直接经实例重载全局注册()
        {
            IDbValueConverter<string> converter = new IdentityConverter();

            Assert.NotNull(converter);
        }

        #endregion

        #region 列级构建与读写路径

        [Fact]
        public void 列级_继承基类的转换器_构建成功()
        {
            var metadata = XbcDbEntity.EntityMetadataCache<GuardedTokenEntity>.Metadata;
            var column = metadata.GetColumn("Token");

            Assert.NotNull(column);
            Assert.NotNull(column.ConverterInstance);
        }

        [Fact]
        public void 写路径_属性值经守卫转换_空串恒空串_null走DBNull()
        {
            var metadata = XbcDbEntity.EntityMetadataCache<GuardedTokenEntity>.Metadata;
            var column = metadata.GetColumn("Token");

            var entity = new GuardedTokenEntity { Id = 1, Token = "t1" };
            Assert.Equal("enc:t1", column.GetValueForDb(entity));

            entity.Token = "";
            Assert.Equal("", column.GetValueForDb(entity));

            entity.Token = null;
            Assert.Equal(DBNull.Value, column.GetValueForDb(entity));
        }

        [Fact]
        public async Task 读路径_存储文本剥前缀_DBNull行属性为null()
        {
            var rows = await EntityMapper<GuardedTokenEntity>.MapListAsync(CreateTokenReader("enc:t"));

            Assert.Equal(7, rows[0].Id);
            Assert.Equal("t", rows[0].Token);

            var nullRows = await EntityMapper<GuardedTokenEntity>.MapListAsync(CreateTokenReader(null));

            Assert.Null(nullRows[0].Token);
        }

        #endregion
    }
}
