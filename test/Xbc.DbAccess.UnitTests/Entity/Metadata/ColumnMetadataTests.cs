using System.Data;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.Sqlite;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// ColumnMetadata 的单元测试。
    /// </summary>
    public class ColumnMetadataTests
    {
        #region 测试实体

        public class TestEntity
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public int? Age { get; set; }
            public DateTime CreatedAt { get; set; }
            public Guid? ExternalId { get; set; }
        }

        public enum TestStatus
        {
            Active,
            Inactive
        }

        public class EnumEntity
        {
            public TestStatus Status { get; set; }
        }

        /// <summary>
        /// 构建测试用的 ColumnMetadata 实例（通过 Builder 构建，符合生产代码路径）。
        /// </summary>
        private static ColumnMetadata BuildMetadata(string propertyName, Action<ColumnMetadataConfig> configure = null)
        {
            var property = typeof(TestEntity).GetProperty(propertyName);
            var config = new ColumnMetadataConfig { PropertyInfo = property };
            configure?.Invoke(config);
            return ColumnMetadataBuilder.Build(typeof(TestEntity), config, null);
        }

        /// <summary>
        /// 构建枚举属性的测试用 ColumnMetadata 实例（转换链变形存储形态的载体）。
        /// </summary>
        private static ColumnMetadata BuildEnumMetadata(Action<ColumnMetadataConfig> configure = null)
        {
            var property = typeof(EnumEntity).GetProperty("Status");
            var config = new ColumnMetadataConfig { PropertyInfo = property };
            configure?.Invoke(config);
            return ColumnMetadataBuilder.Build(typeof(EnumEntity), config, null);
        }

        #endregion

        #region 属性测试

        [Fact]
        public void PropertyName_应返回属性名()
        {
            var metadata = BuildMetadata("Name");
            Assert.Equal("Name", metadata.PropertyName);
        }

        [Fact]
        public void PropertyType_应返回属性类型()
        {
            var metadata = BuildMetadata("Id");
            Assert.Equal(typeof(int), metadata.PropertyType);
        }

        [Fact]
        public void ColumnName_设置后_应返回设置的值()
        {
            var metadata = BuildMetadata("Name", b => b.ColumnName = "user_name");
            Assert.Equal("user_name", metadata.ColumnName);
        }

        [Fact]
        public void IsPrimaryKey_默认应为False()
        {
            var metadata = BuildMetadata("Id");
            Assert.False(metadata.IsPrimaryKey);
        }

        [Fact]
        public void IsPrimaryKey_设置为True后_应返回True()
        {
            var metadata = BuildMetadata("Id", b => b.IsPrimaryKey = true);
            Assert.True(metadata.IsPrimaryKey);
        }

        [Fact]
        public void IsIdentity_默认应为False()
        {
            var metadata = BuildMetadata("Id");
            Assert.False(metadata.IsIdentity);
        }

        [Fact]
        public void IsIdentity_设置为True后_应返回True()
        {
            var metadata = BuildMetadata("Id", b => b.IsIdentity = true);
            Assert.True(metadata.IsIdentity);
        }

        #endregion

        #region 可空类型测试

        [Fact]
        public void UnderlyingType_可空Int_应为Int32()
        {
            var metadata = BuildMetadata("Age");
            Assert.Equal(typeof(int), metadata.UnderlyingType);
        }

        [Fact]
        public void UnderlyingType_可空Guid_应为Guid()
        {
            var metadata = BuildMetadata("ExternalId");
            Assert.Equal(typeof(Guid), metadata.UnderlyingType);
        }

        #endregion

        #region DbNullHandling 测试

        [Fact]
        public void DbNullHandling_未声明时_可空属性解析为SkipAssignment()
        {
            var metadata = BuildMetadata("Name");
            Assert.Equal(DbNullHandling.SkipAssignment, metadata.DbNullHandling);
        }

        [Theory]
        [InlineData(DbNullHandling.Default, DbNullHandling.SkipAssignment)]// 可空属性 Default 解析为跳过赋值
        [InlineData(DbNullHandling.ThrowException, DbNullHandling.ThrowException)]// 声明抛异常原样保留
        [InlineData(DbNullHandling.SkipAssignment, DbNullHandling.SkipAssignment)]// 声明跳过赋值原样保留
        [InlineData(DbNullHandling.ProviderException, DbNullHandling.SkipAssignment)]// 可空属性声明 ProviderException 退化为跳过赋值
        public void DbNullHandling_按属性类型解析为实际策略(DbNullHandling declared, DbNullHandling resolved)
        {
            var metadata = BuildMetadata("Name", b => b.DbNullHandling = declared);
            Assert.Equal(resolved, metadata.DbNullHandling);
        }

        [Fact]
        public void DbNullHandling_非可空值类型声明ProviderException_保持ProviderException()
        {
            var metadata = BuildMetadata("Id", b => b.DbNullHandling = DbNullHandling.ProviderException);
            Assert.Equal(DbNullHandling.ProviderException, metadata.DbNullHandling);
        }

        #endregion

        #region DbType 测试

        [Fact]
        public void DbType_未设置_应为Null()
        {
            var metadata = BuildMetadata("Name");
            Assert.Null(metadata.DbType);
        }

        [Theory]
        [InlineData(DbType.String)]
        [InlineData(DbType.Int32)]
        [InlineData(DbType.DateTime)]
        [InlineData(DbType.Guid)]
        public void DbType_设置后_应返回设置的值(DbType dbType)
        {
            var metadata = BuildMetadata("Name", b => b.DbType = dbType);
            Assert.Equal(dbType, metadata.DbType);
        }

        #endregion

        #region CreateParameter 值转换测试

        [Fact]
        public void CreateParameter_Null值_应绑定DBNull()
        {
            var metadata = BuildMetadata("Name");
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Name", null);
            Assert.Equal(DBNull.Value, parameter.Value);
        }

        [Fact]
        public void CreateParameter_字符串值_应原样绑定()
        {
            var metadata = BuildMetadata("Name");
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Name", "Test");
            Assert.Equal("Test", parameter.Value);
        }

        [Fact]
        public void CreateParameter_整数值_应原样绑定()
        {
            var metadata = BuildMetadata("Id");
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Id", 42);
            Assert.Equal(42, parameter.Value);
        }

        [Fact]
        public void CreateParameter_DateTime值_应原样绑定()
        {
            var metadata = BuildMetadata("CreatedAt");
            var dateTime = new DateTime(2024, 1, 15);
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "CreatedAt", dateTime);
            Assert.Equal(dateTime, parameter.Value);
        }

        [Fact]
        public void CreateParameter_Guid值_应原样绑定()
        {
            var metadata = BuildMetadata("ExternalId");
            var guid = Guid.NewGuid();
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "ExternalId", guid);
            Assert.Equal(guid, parameter.Value);
        }

        [Fact]
        public void CreateParameter_可空Int有值_应绑定整数值()
        {
            var metadata = BuildMetadata("Age");
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Age", 25);
            Assert.Equal(25, parameter.Value);
        }

        [Fact]
        public void CreateParameter_可空Int为Null_应绑定DBNull()
        {
            var metadata = BuildMetadata("Age");
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Age", null);
            Assert.Equal(DBNull.Value, parameter.Value);
        }

        [Fact]
        public void CreateParameter_Null值声明DbType_应沿用声明DbType()
        {
            // null 存储值无类型可推断：NULL 参数须沿用声明 DbType 提供类型上下文
            var metadata = BuildMetadata("Name", b => b.DbType = DbType.String);
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Name", null);
            Assert.Equal(DBNull.Value, parameter.Value);
            Assert.Equal(DbType.String, parameter.DbType);
        }

        [Fact]
        public void CreateParameter_类型一致值声明DbType_应沿用声明DbType()
        {
            var metadata = BuildMetadata("Id", b => b.DbType = DbType.Int32);
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Id", 42);
            Assert.Equal(42, parameter.Value);
            Assert.Equal(DbType.Int32, parameter.DbType);
        }

        [Fact]
        public void CreateParameter_转换链变形存储值_声明DbType置Null交提供程序推断()
        {
            // EnumAsString 名称字符串与属性域枚举类型不同：声明 DbType 描述存储列，判定须基于转换产物
            //（矛盾配置如声明 Int32 不得强绑到字符串存储值上，交提供程序按值推断）
            var metadata = BuildEnumMetadata(b =>
            {
                b.EnumAsString = true;
                b.DbType = DbType.Int32;
            });
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Status", TestStatus.Active);
            Assert.Equal("Active", parameter.Value);
            Assert.NotEqual(DbType.Int32, parameter.DbType);
        }

        [Fact]
        public void CreateParameter_域外值声明DbType_应置Null交提供程序推断()
        {
            // 类型提升的域外值（int 列收 double）不入列声明域：置 null 交推断
            var metadata = BuildMetadata("Id", b => b.DbType = DbType.Int32);
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "Id", 3.7);
            Assert.Equal(3.7, parameter.Value);
            Assert.NotEqual(DbType.Int32, parameter.DbType);
        }

        #endregion

        #region ConvertToDb 枚举名存储（EnumAsString）转换测试

        [Fact]
        public void ConvertToDb_EnumAsString弱类型字符串名_按名称解析为枚举后返回名称()
        {
            // 弱类型集合元素（List<object>{ "Inactive" } 经非泛型 Contains/等值比较带入）：按名称解析
            //（忽略大小写），解析产物取名称字符串与存储域一致
            var metadata = BuildEnumMetadata(b => b.EnumAsString = true);
            Assert.Equal("Inactive", metadata.ConvertToDb("inactive"));
        }

        [Fact]
        public void ConvertToDb_EnumAsString非法名称_抛ArgumentException且消息含值与枚举类型()
        {
            // 解析失败显式失败：不静默直通绑定名称字符串（与存储域比对永不命中，只会静默空结果）
            var metadata = BuildEnumMetadata(b => b.EnumAsString = true);
            var exception = Assert.Throws<ArgumentException>(() => metadata.ConvertToDb("Draft2"));

            Assert.Contains("Draft2", exception.Message);
            Assert.Contains("TestStatus", exception.Message);
        }

        [Fact]
        public void ConvertToDb_EnumAsString底层化整数_按枚举类型重建实例后返回名称()
        {
            // 谓词路径传入的值可能已被表达式编译器底层化为整数（Convert 节点求值结果）：ToObject 重建枚举实例
            var metadata = BuildEnumMetadata(b => b.EnumAsString = true);
            Assert.Equal("Inactive", metadata.ConvertToDb(1));
        }

        #endregion

        #region GetValueForDb 测试

        [Fact]
        public void GetValueForDb_实体属性值_应返回转换后的值()
        {
            var metadata = BuildMetadata("Name");
            var entity = new TestEntity { Name = "TestName" };
            var result = metadata.GetValueForDb(entity);
            Assert.Equal("TestName", result);
        }

        [Fact]
        public void GetValueForDb_实体属性为Null_应返回DBNull()
        {
            var metadata = BuildMetadata("Name");
            var entity = new TestEntity { Name = null };
            var result = metadata.GetValueForDb(entity);
            Assert.Equal(DBNull.Value, result);
        }

        [Fact]
        public void GetValueForDb_整型属性值_应返回整数值()
        {
            var metadata = BuildMetadata("Id");
            var entity = new TestEntity { Id = 100 };
            var result = metadata.GetValueForDb(entity);
            Assert.Equal(100, result);
        }

        #endregion

        #region BackfillIdentity 测试

        [Fact]
        public void BackfillIdentity_整数值_应设置到实体属性()
        {
            var metadata = BuildMetadata("Id", b => b.IsPrimaryKey = true);
            var entity = new TestEntity();
            metadata.BackfillIdentity(entity, 42);
            Assert.Equal(42, entity.Id);
        }

        [Fact]
        public void BackfillIdentity_数值类型不一致_应兼容转换后赋值()
        {
            var metadata = BuildMetadata("Id", b => b.IsPrimaryKey = true);
            var entity = new TestEntity();
            // 模拟 SQLite LAST_INSERT_ROWID() 恒返回 Int64 的场景
            metadata.BackfillIdentity(entity, 42L);
            Assert.Equal(42, entity.Id);
        }

        #endregion

        #region 自定义转换器测试

        public class CustomGuidConverter : IDbValueConverter<Guid>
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

        [Fact]
        public void CreateParameter_使用自定义转换器_应调用转换器()
        {
            var metadata = BuildMetadata("ExternalId", b =>
            {
                b.ConverterType = typeof(CustomGuidConverter);
            });

            var guid = Guid.NewGuid();
            var parameter = metadata.CreateParameterForProperty(SqliteParameterBuilder.Instance, "ExternalId", guid);
            Assert.Equal(guid.ToString("N"), parameter.Value);
        }

        #endregion
    }
}
