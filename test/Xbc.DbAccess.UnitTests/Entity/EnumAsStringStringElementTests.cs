using System.Linq.Expressions;
using Xbc.DbAccess.Common;
using Xbc.DbAccess.Entity;
using Xbc.DbAccess.Sqlite;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// EnumAsString 枚举列的 Contains 谓词，弱类型集合元素为字符串枚举名
    ///（如 <c>List&lt;object&gt;{ "Draft" }</c>）时的按名称解析语义：目标类型为枚举且值为 string 时在
    /// ColumnMetadata.ConvertToDb 的 EnumAsString 分支按名称解析（Enum.Parse 忽略大小写，解析失败抛
    /// ArgumentException），谓词值侧与 IN 元素路径均经列转换链进入，两分支对称受益。
    /// <para>对照项：强类型枚举集合正常走转换链，元素参数化为存储域名称字符串。</para>
    /// </summary>
    public class EnumAsStringStringElementTests
    {
        #region 测试实体

        public enum GOrderStatus
        {
            Draft = 0,
            Submitted = 1
        }

        [XbcDbEntity.Table("GEnumRows")]
        public class GEnumRow
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            [XbcDbEntity.Column(EnumAsString = true)]
            public GOrderStatus Status { get; set; }
        }

        #endregion

        private static WhereClauseTranslation Translate(Expression<Func<GEnumRow, bool>> predicate)
        {
            return new WhereClauseTranslator(
                EntityMetadataCache<GEnumRow>.Metadata,
                SqliteDialect.Instance,
                SqliteParameterBuilder.Instance,
                new ParameterNameAllocator())
                .Translate(predicate);
        }

        [Fact]
        public void Translate_Contains弱类型集合含字符串枚举名_按名称解析参数化为名称字符串()
        {
            var statuses = new List<object> { "Draft" };

            // string 枚举名经 EntityValueConverter.ToDbValue 按名称解析（忽略大小写）转为枚举，
            // EnumAsString 列参数化为存储域名称字符串
            var result = Translate(r => statuses.Contains(r.Status));

            Assert.Equal("\"Status\" IN (@Status_0)", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("Draft", parameter.Value);
        }

        [Fact]
        public void Translate_强类型枚举集合_元素参数化为名称字符串()
        {
            // 对照：强类型枚举集合正常走 EnumAsString 转换链，元素参数化为存储域名称字符串
            var statuses = new List<GOrderStatus> { GOrderStatus.Draft };

            var result = Translate(r => statuses.Contains(r.Status));

            Assert.Equal("\"Status\" IN (@Status_0)", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("Draft", parameter.Value);
        }
    }
}
