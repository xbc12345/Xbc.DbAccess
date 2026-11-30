using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体列值转换器静态类，提供实体属性值与数据库值之间的通用转换功能（框架实体读写/聚合路径内部使用）。
    /// <para>两个方向策略相反：<see cref="FromDbValue"/>（数据库值 → 目标类型）有损映射<b>显式失败</b>，值已离开数据库、无处保持原值；</para>
    /// <para><see cref="ToDbValue(object, Type)"/>（属性值 → 目标列类型）有损/超范围<b>保持原值</b>交存储层裁决，值尚未进入存储，int 列 = 3.7 自然不命中、超范围报错语义不变。</para>
    /// <para><see cref="ToDbValue(object)"/> 为无损表示转换（枚举转底层整数、null 转 DBNull、其余直通）。</para>
    /// <para>无防护的通用转换引擎是 <see cref="DbValueConvert.ChangeType(object, Type)"/>，手写 SQL 标量结果的类型对齐请直接使用它。</para>
    /// </summary>
    internal static class EntityValueConverter
    {
        /// <summary>
        /// 将数据库值转换为目标类型（<see cref="FromDbValue(object, Type)"/> 的类型化便捷入口，守卫策略一致）。
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="dbValue">数据库值。</param>
        /// <returns>转换后的属性值。</returns>
        public static T FromDbValue<T>(object dbValue)
        {
            return (T)FromDbValue(dbValue, typeof(T));
        }

        /// <summary>
        /// 将数据库值转换为目标类型。
        /// <para>有损舍入防护（与直读路径、谓词路径共用 <see cref="NumericLosslessConvert"/> 的统一判定）：小数源
        ///（double/float/decimal）映射到整数族/char 目标且值带非零小数部分时，<see cref="DbValueConvert.ChangeType(object, Type)"/>
        /// 会静默四舍五入（3.7 → 4）产生错数据。</para>
        /// <para>读取路径的值已离开数据库、无处保持原值，显式失败优于静默错数据。</para>
        /// </summary>
        /// <param name="dbValue">数据库值。</param>
        /// <param name="targetType">目标类型。</param>
        /// <returns>转换后的属性值。</returns>
        public static object FromDbValue(object dbValue, Type targetType)
        {
            var runtimeType = dbValue.GetType();
            var underlyingTarget = Nullable.GetUnderlyingType(targetType) ?? targetType;

            // 有损舍入守卫（读取侧策略：显式失败；谓词侧对称地保持原值，见 ToDbValue(object, Type)）
            if (NumericLosslessConvert.IsLossyFractionalConversion(dbValue, runtimeType, underlyingTarget))
                throw new InvalidOperationException($"数据库返回值 '{dbValue}'（{runtimeType}）带非零小数部分，无法无损映射到目标类型 '{underlyingTarget}'，如需取整请在 SQL 中显式 CAST。");

            return DbValueConvert.ChangeType(dbValue, targetType);
        }

        /// <summary>
        /// 将属性值先对齐到目标列类型、再转换为数据库值（写方向守卫原语，与 <see cref="FromDbValue"/> 策略相反）。
        /// <para>对齐仅限无损形态：有损舍入与窄化超范围均保持原值，交数据库/驱动按原值裁决（判定集中于 <see cref="NumericLosslessConvert"/>）。</para>
        /// </summary>
        /// <param name="value">属性值（null 转为 <see cref="DBNull"/>）。</param>
        /// <param name="targetType">目标列的 .NET 值类型（可空类型自动解包为基础类型）。</param>
        /// <returns>数据库值。</returns>
        public static object ToDbValue(object value, Type targetType)
        {
            if (value == null)
                return DBNull.Value;

            var runtimeType = value.GetType();
            var underlyingTarget = Nullable.GetUnderlyingType(targetType) ?? targetType;

            if (runtimeType != underlyingTarget && runtimeType != typeof(object) && underlyingTarget != typeof(object))
            {
                // 数值族互转、数值 → char（includeNullable: false，装箱值的运行时类型不可能是 Nullable）。
                // 对齐对象是表达式求值的类型提升值：如 char 列 == 77（'M' 提升为 int，不对齐则字符列静默不命中）、int 列 == 3.7（提升为 double）
                if (TypeHelper.IsNumeric(runtimeType, includeNullable: false)
                    && (TypeHelper.IsNumeric(underlyingTarget, includeNullable: false) || underlyingTarget == typeof(char)))
                {
                    // 有损舍入防护：保持原值交存储层隐式比较，与手写 SQL 语义一致
                    if (NumericLosslessConvert.IsLossyFractionalConversion(value, runtimeType, underlyingTarget))
                        return value;

                    // 域内对齐转换本体：把提升后的运行时值对齐回目标列类型（int 闭包值 → short 列、77 → char、3.0 → int）。
                    // 能到达此处的小数源必为整数值（非零小数已被上方守卫拦截），整数窄化超范围经 OverflowException
                    // 兜底，与有损舍入同一策略：保持原值交存储层
                    try
                    {
                        return Convert.ChangeType(value, underlyingTarget);
                    }
                    catch (OverflowException)
                    {
                        // 窄化超范围：保持原值，报错语义交还存储层
                        return value;
                    }
                }

                // 弱类型集合（List<object> { "M" } 等）经非泛型 Contains 路径带入的 string 值给 char 列
                //（codes.Contains(u.Code)）：单字符字符串转为 char
                if (underlyingTarget == typeof(char) && runtimeType == typeof(string))
                {
                    var text = (string)value;
                    if (text.Length == 1)
                        return text[0];
                }

                // 弱类型集合（List<object> { "Draft" } 等）经非泛型 Contains/等值比较路径带入的 string 值给枚举列：
                // 按名称解析（忽略大小写），与单字符字符串→char 的转换对称；
                // 解析失败保留抛 ArgumentException 的行为（不静默直通绑定名称字符串，与存储域比对永不命中）。
                // 解析产物重新赋值后落到末尾的无损对齐（枚举 → 底层整数），与强类型枚举值的绑定形态一致
                if (underlyingTarget.IsEnum && runtimeType == typeof(string))
                {
                    try
                    {
                        value = Enum.Parse(underlyingTarget, (string)value, ignoreCase: true);
                    }
                    catch (ArgumentException ex)
                    {
                        throw new ArgumentException($"枚举值 '{value}' 不是枚举类型 '{underlyingTarget.Name}' 的有效名称，无法按名称解析。", ex);
                    }
                }
            }

            // 类型对齐或对齐范围外：无损表示转换（枚举转底层整数、其余直通）
            return ToDbValue(value);
        }

        /// <summary>
        /// 将属性值无损表示转换为数据库值：枚举转底层整数、null 转 <see cref="DBNull"/>、其余直通。
        /// <para>带目标列类型的对齐转换见重载 <see cref="ToDbValue(object, Type)"/>。</para>
        /// </summary>
        /// <param name="value">属性值。</param>
        /// <returns>数据库值。</returns>
        public static object ToDbValue(object value)
        {
            // 处理可空类型的 null 值（可空类型装箱后：无值时即为 null 引用，有值时为底层类型的装箱实例，不保留 Nullable 包装）
            if (value == null)
                return DBNull.Value;

            // 对于枚举类型，转换为底层整数类型
            var valueType = value.GetType();
            if (valueType.IsEnum)
                return Convert.ChangeType(value, Enum.GetUnderlyingType(valueType));

            // 对于其他类型，直接返回（假设可以直接存入数据库）
            // 如果需要复杂转换，应该使用自定义的 IDbValueConverter 实现
            return value;
        }
    }
}
