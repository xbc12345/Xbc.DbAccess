using Moq;
using System.Data.Common;
using Xbc.DbAccess.Entity;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 全局转换器注册表测试需串行执行（注册表为全局静态状态），每个测试前后 Reset 解冻并清空。
    /// </summary>
    [CollectionDefinition("DbValueConverterRegistrySerial", DisableParallelization = true)]
    public class DbValueConverterRegistrySerialCollection
    {
    }

    [Collection("DbValueConverterRegistrySerial")]
    public class DbValueConverterRegistryTests : IDisposable
    {
        #region 测试用的转换器

        public class GuidStringConverter : IDbValueConverter<Guid>
        {
            public Guid ConvertFrom(object dbValue)
            {
                if (dbValue is string str)
                    return Guid.Parse(str);
                return (Guid)dbValue;
            }

            public object ConvertTo(Guid value)
            {
                return value.ToString("N");
            }
        }

        public class DateTimeOffsetConverter : IDbValueConverter<DateTimeOffset>
        {
            public DateTimeOffset ConvertFrom(object dbValue)
            {
                if (dbValue is DateTime dt)
                    return new DateTimeOffset(dt);
                return (DateTimeOffset)dbValue;
            }

            public object ConvertTo(DateTimeOffset value)
            {
                return value.UtcDateTime;
            }
        }

        #endregion

        public DbValueConverterRegistryTests()
        {
            // 每个测试前重置注册表（清空并解冻），隔离串行集合内前序测试与查询类测试留下的冻结状态
            DbValueConverterRegistry.ResetForTest();
        }

        public void Dispose()
        {
            // 类结束后兜底重置，避免污染其他测试类（如 ColumnMetadataTests 读取全局转换器）
            DbValueConverterRegistry.ResetForTest();
        }

        #region Register<T>(IDbValueConverter<T>) 测试

        [Fact]
        public void Register_IDbValueConverter_应注册双向转换器()
        {
            var converter = new GuidStringConverter();

            DbValueConverterRegistry.Register(converter);

            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(Guid));
            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(Guid));

            Assert.NotNull(fromConverter);
            Assert.NotNull(toConverter);
        }

        [Fact]
        public void Register_IDbValueConverter_null转换器_应抛出ArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => DbValueConverterRegistry.Register<Guid>(null));
        }

        [Fact]
        public void Register_IDbValueConverter_重复注册_应覆盖原有转换器()
        {
            var converter1 = new GuidStringConverter();

            DbValueConverterRegistry.Register(converter1);

            // 使用委托方式注册新的转换器来覆盖
            Func<object, Guid> convertFrom = dbValue => new Guid("12345678-1234-1234-1234-123456789012");
            Func<Guid, object> convertTo = value => "overridden";

            DbValueConverterRegistry.Register(convertFrom, convertTo);

            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(Guid));
            var result = toConverter(Guid.NewGuid());

            // 新转换器应该返回 "overridden" 而不是 GUID 字符串
            Assert.Equal("overridden", result);
        }

        #endregion

        #region Register<T>(Func<object, T>, Func<T, object>) 测试

        [Fact]
        public void Register_委托_应注册双向转换器()
        {
            Func<object, int> convertFrom = dbValue => Convert.ToInt32(dbValue) * 2;
            Func<int, object> convertTo = value => value / 2;

            DbValueConverterRegistry.Register(convertFrom, convertTo);

            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(int));
            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(int));

            Assert.NotNull(fromConverter);
            Assert.NotNull(toConverter);
        }

        [Fact]
        public void Register_委托_convertFrom为null_应抛出ArgumentNullException()
        {
            Func<int, object> convertTo = value => value;

            Assert.Throws<ArgumentNullException>(() => DbValueConverterRegistry.Register<int>(null, convertTo));
        }

        [Fact]
        public void Register_委托_convertTo为null_应抛出ArgumentNullException()
        {
            Func<object, int> convertFrom = dbValue => Convert.ToInt32(dbValue);

            Assert.Throws<ArgumentNullException>(() => DbValueConverterRegistry.Register(convertFrom, (Func<int, object>)null));
        }

        [Fact]
        public void Register_委托_转换功能应正常工作()
        {
            Func<object, Guid> convertFrom = dbValue => Guid.Parse((string)dbValue);
            Func<Guid, object> convertTo = value => value.ToString("D");

            DbValueConverterRegistry.Register(convertFrom, convertTo);

            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(Guid));
            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(Guid));

            var guid = Guid.NewGuid();
            var dbValue = toConverter(guid);
            var convertedBack = fromConverter(dbValue);

            Assert.IsType<string>(dbValue);
            Assert.Equal(guid, convertedBack);
        }

        #endregion

        #region T 为 string 的全局转换器测试

        /// <summary>直接实现 IDbValueConverter&lt;string&gt; 的合法全局转换器（string → 文本存储，写向加前缀、读向剥前缀），守卫在实现内。</summary>
        public class GuardedTextConverter : IDbValueConverter<string>
        {
            // null/DBNull/空串双向守卫：null→null、空串恒空串，非空业务值加 enc: 前缀
            public object ConvertTo(string value) => value == null || value.Length == 0 ? value! : "enc:" + value;

            public string ConvertFrom(object dbValue)
            {
                if (dbValue is null || dbValue is DBNull) return null!;
                var text = (string)dbValue;
                return text.Length == 0 ? text : text.Substring(4);
            }
        }

        /// <summary>未继承基类的自由文本转换器。</summary>
        public class FreeTextConverter : IDbValueConverter<string>
        {
            public string ConvertFrom(object dbValue) => dbValue?.ToString()!;

            public object ConvertTo(string value) => value;
        }

        [Fact]
        public void Register_委托_string类型_应注册双向转换器()
        {
            // 基类不强制：委托形态的 string 转换器同样允许注册（空串/null 语义由实现方保证）
            Func<object, string> convertFrom = dbValue => dbValue?.ToString()!;
            Func<string, object> convertTo = value => value;

            DbValueConverterRegistry.Register(convertFrom, convertTo);

            Assert.NotNull(DbValueConverterRegistry.GetToDbValueConverter(typeof(string)));
            Assert.Equal("abc", DbValueConverterRegistry.GetFromDbValueConverter(typeof(string))("abc"));
        }

        [Fact]
        public void Register_实例_string类型未继承基类_应注册()
        {
            // 框架不强制基类：直接实现 IDbValueConverter<string> 的 string 转换器同样允许注册
            DbValueConverterRegistry.Register<string>(new FreeTextConverter());

            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(string));
            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(string));

            Assert.NotNull(toConverter);
            Assert.NotNull(fromConverter);
            Assert.Equal("abc", toConverter("abc"));
            Assert.Equal("abc", fromConverter("abc"));
        }

        [Fact]
        public void Register_实例_string类型继承基类_应注册并带守卫()
        {
            DbValueConverterRegistry.Register<string>(new GuardedTextConverter());

            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(string));
            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(string));

            Assert.NotNull(toConverter);
            Assert.NotNull(fromConverter);

            // to 侧注册表守卫：null/DBNull 统一走 DBNull；from 侧守卫在转换器实现内（null/DBNull 映射 null），
            // 空串恒空串、非空值经转换核心
            Assert.Equal(DBNull.Value, toConverter(null));
            Assert.Equal("", toConverter(""));
            Assert.Equal("enc:abc", toConverter("abc"));
            Assert.Null(fromConverter(null));
            Assert.Equal("abc", fromConverter("enc:abc"));
        }

        #endregion

        #region Unregister<T> 测试

        [Fact]
        public void Unregister_已注册类型_应移除转换器()
        {
            var converter = new GuidStringConverter();
            DbValueConverterRegistry.Register(converter);

            DbValueConverterRegistry.Unregister<Guid>();

            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(Guid));
            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(Guid));

            Assert.Null(fromConverter);
            Assert.Null(toConverter);
        }

        [Fact]
        public void Unregister_未注册类型_不应抛出异常()
        {
            var exception = Record.Exception(() => DbValueConverterRegistry.Unregister<long>());

            Assert.Null(exception);
        }

        #endregion

        #region GetFromConverter 测试

        [Fact]
        public void GetFromConverter_已注册类型_应返回转换器()
        {
            var converter = new GuidStringConverter();
            DbValueConverterRegistry.Register(converter);

            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(Guid));

            Assert.NotNull(fromConverter);
        }

        [Fact]
        public void GetFromConverter_未注册类型_应返回null()
        {
            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(long));

            Assert.Null(fromConverter);
        }

        [Fact]
        public void GetFromConverter_null类型_应抛出ArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => DbValueConverterRegistry.GetFromDbValueConverter(null));
        }

        [Fact]
        public void GetFromConverter_转换器应正确转换值()
        {
            var converter = new GuidStringConverter();
            DbValueConverterRegistry.Register(converter);

            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(Guid));
            var guidString = "12345678-1234-1234-1234-123456789012";
            var result = fromConverter(guidString);

            Assert.IsType<Guid>(result);
            Assert.Equal(Guid.Parse(guidString), result);
        }

        #endregion

        #region GetToConverter 测试

        [Fact]
        public void GetToConverter_已注册类型_应返回转换器()
        {
            var converter = new GuidStringConverter();
            DbValueConverterRegistry.Register(converter);

            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(Guid));

            Assert.NotNull(toConverter);
        }

        [Fact]
        public void GetToConverter_未注册类型_应返回null()
        {
            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(long));

            Assert.Null(toConverter);
        }

        [Fact]
        public void GetToConverter_null类型_应抛出ArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => DbValueConverterRegistry.GetToDbValueConverter(null));
        }

        [Fact]
        public void GetToConverter_转换器应正确转换值()
        {
            var converter = new GuidStringConverter();
            DbValueConverterRegistry.Register(converter);

            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(Guid));
            var guid = Guid.NewGuid();
            var result = toConverter(guid);

            Assert.IsType<string>(result);
            Assert.Equal(guid.ToString("N"), result);
        }

        #endregion

        #region 复杂类型转换测试

        [Fact]
        public void Register_复杂类型_DateTimeOffset转换应正常工作()
        {
            var converter = new DateTimeOffsetConverter();
            DbValueConverterRegistry.Register(converter);

            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(DateTimeOffset));
            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(DateTimeOffset));

            var now = DateTimeOffset.Now;
            var dbValue = toConverter(now);
            var convertedBack = fromConverter(dbValue);

            Assert.IsType<DateTime>(dbValue);
            Assert.Equal(now, convertedBack);
        }

        [Fact]
        public void Register_值类型转换_应正确处理DBNull()
        {
            Func<object, int?> convertFrom = dbValue => dbValue == DBNull.Value ? null : Convert.ToInt32(dbValue);
            Func<int?, object> convertTo = value => value.HasValue ? value.Value : DBNull.Value;

            DbValueConverterRegistry.Register(convertFrom, convertTo);

            var fromConverter = DbValueConverterRegistry.GetFromDbValueConverter(typeof(int?));
            var toConverter = DbValueConverterRegistry.GetToDbValueConverter(typeof(int?));

            Assert.NotNull(fromConverter);
            Assert.NotNull(toConverter);

            var nullResult = fromConverter(DBNull.Value);
            Assert.Null(nullResult);
        }

        #endregion

        #region 冻结语义测试

        [Fact]
        public void Register_首次读取后_注册应抛出冻结异常()
        {
            DbValueConverterRegistry.GetFromDbValueConverter(typeof(Guid));// 首次读取即冻结

            var exception = Assert.Throws<InvalidOperationException>(
                () => DbValueConverterRegistry.Register(new GuidStringConverter()));

            Assert.Contains("已冻结", exception.Message);
        }

        [Fact]
        public void Unregister_首次读取后_注销应抛出冻结异常()
        {
            DbValueConverterRegistry.GetToDbValueConverter(typeof(Guid));

            Assert.Throws<InvalidOperationException>(() => DbValueConverterRegistry.Unregister<Guid>());
        }

        [Fact]
        public void Reset_冻结后重置_应解冻并可重新注册()
        {
            DbValueConverterRegistry.GetFromDbValueConverter(typeof(Guid));
            DbValueConverterRegistry.ResetForTest();

            DbValueConverterRegistry.Register(new GuidStringConverter());

            Assert.NotNull(DbValueConverterRegistry.GetToDbValueConverter(typeof(Guid)));
        }

        #endregion
    }
}
