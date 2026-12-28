using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// 实体列值转换器的读取守卫与写方向转换分支覆盖测试（Stryker NoCoverage 补测，直接调内部静态方法）：
    /// 读取侧（ConvertFrom）有损小数映射显式失败、整数值小数源无损放行；
    /// 写方向（ConvertTo）整数窄化超范围保持原值交存储层裁决、单字符字符串转为 char、多字符与域外形态直通。
    /// </summary>
    public class EntityValueConverterCoverageTests
    {
        #region ConvertFrom（读取侧：有损映射显式失败）

        [Fact]
        public void ConvertFrom_FractionalDoubleToInteger_Throws()
        {
            // double 3.7 映射 int 目标带非零小数部分：ChangeType 会静默四舍五入产生错数据，读取侧显式失败
            var ex = Assert.Throws<InvalidCastException>(
                () => XbcDbEntity.EntityValueConverter.FromDbValue<int>(3.7));

            Assert.Contains("3.7", ex.Message);
            Assert.Contains("非零小数部分", ex.Message);
        }

        [Fact]
        public void ConvertFrom_FractionalDecimalToLong_Throws()
        {
            // decimal 与 double/float 同为小数源：带非零小数部分映射整数族同样显式失败
            Assert.Throws<InvalidCastException>(
                () => XbcDbEntity.EntityValueConverter.FromDbValue<long>(3.5m));
        }

        [Fact]
        public void ConvertFrom_ZeroFractionalValue_MapsWithoutLoss()
        {
            // 整数值的小数源（3.0）为无损形态，应正常映射而非误拒
            Assert.Equal(3, XbcDbEntity.EntityValueConverter.FromDbValue<int>(3.0));
            Assert.Equal(3L, XbcDbEntity.EntityValueConverter.FromDbValue<long>(3.0m));
        }

        [Fact]
        public void ConvertFrom_FractionalDecimalToChar_ThrowsInvalidCastException()
        {
            // 小数装箱值到 char 无内建转换（Decimal.ToChar 直接抛）：非静默形态不做预检，裸抛 InvalidCastException
            Assert.Throws<InvalidCastException>(
                () => XbcDbEntity.EntityValueConverter.FromDbValue<char>(3.7m));
        }

        #endregion

        #region ConvertTo（写方向：窄化超范围保持原值）

        [Fact]
        public void ConvertTo_LongOverflowIntoInt_KeepsOriginalValue()
        {
            // long 2^31 超出 int 范围：Convert.ChangeType 抛 OverflowException，捕获后保持原值交存储层裁决
            var result = XbcDbEntity.EntityValueConverter.ToDbValue(2_147_483_648L, typeof(int));

            Assert.Equal(2_147_483_648L, (long)result);
        }

        [Fact]
        public void ConvertTo_LongNarrowIntoShort_MapsInValue()
        {
            // 范围内的整数窄化（300 → short）：经 Convert.ChangeType 正常对齐
            var result = XbcDbEntity.EntityValueConverter.ToDbValue(300L, typeof(short));

            Assert.Equal((short)300, (short)result);
        }

        #endregion

        #region ConvertTo（char 列的字符串转换）

        [Fact]
        public void ConvertTo_SingleCharStringToChar_ReturnsChar()
        {
            // 弱类型集合经非泛型 Contains 路径带入的单字符字符串：转为 char（字符列比较才可命中）
            var result = XbcDbEntity.EntityValueConverter.ToDbValue("M", typeof(char));

            Assert.Equal('M', (char)result);
        }

        [Fact]
        public void ConvertTo_MultiCharStringToChar_KeepsString()
        {
            // 多字符字符串不构成 char 转换：无损表示转换直通原值
            var result = XbcDbEntity.EntityValueConverter.ToDbValue("AB", typeof(char));

            Assert.Equal("AB", (string)result);
        }

        [Fact]
        public void ConvertTo_NumericValueToChar_ReturnsChar()
        {
            // 数值提升值（77）给 char 列：走数值 → char 的域内对齐转换（int 列域外路径对照）
            var result = XbcDbEntity.EntityValueConverter.ToDbValue(77, typeof(char));

            Assert.Equal('M', (char)result);
        }

        [Fact]
        public void ConvertTo_DecimalIntegralValueToChar_KeepsOriginalValue()
        {
            // decimal 装箱值（65m）到 char 列无内建转换：InvalidCastException 归入保持原值，交存储层裁决
            var result = XbcDbEntity.EntityValueConverter.ToDbValue(65m, typeof(char));

            Assert.Equal(65m, (decimal)result);
        }

        #endregion
    }
}
