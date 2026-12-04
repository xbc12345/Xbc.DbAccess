namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体值转换器，承载框架实体管道两侧的值转换，查询侧为实体属性赋值（读取）与谓词条件值（参数化），
    /// 写入侧为 Insert/Update 的参数值对齐；与面向用户、无实体概念的裸标量引擎 <see cref="DbValueConvert"/> 划界。
    /// <para>两个方向策略相反：<see cref="FromDbValue"/>（数据库值 → 目标类型）有损映射<b>显式失败</b>，因为值已离开数据库、无处保持原值；</para>
    /// <para><see cref="ToDbValue(object, Type)"/>（属性值 → 目标列类型）有损/超范围<b>保持原值</b>交存储层裁决，因为值尚未进入存储，
    /// 例如 int 列 = 3.7 自然不命中、超范围报错语义不变；对齐后统一执行无损表示转换收尾（枚举转底层整数、其余直通）。</para>
    /// </summary>
    internal static class EntityValueConverter
    {
        /// <summary>
        /// 将数据库值转换为目标类型 <typeparamref name="T"/>（<see cref="FromDbValue(object, Type)"/> 的便捷入口，守卫策略一致）。
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="dbValue">数据库值。</param>
        public static T FromDbValue<T>(object dbValue)
        {
            return (T)FromDbValue(dbValue, typeof(T));
        }

        /// <summary>
        /// 将数据库值转换为目标类型，小数源到整数族/char 目标带无损守卫，有损映射显式失败。
        /// <para>守卫内容：小数源（double/float/decimal）带非零小数部分映射到整数族/char 目标时抛出
        /// <see cref="InvalidOperationException"/>，拒绝 <see cref="DbValueConvert.ChangeType(object, Type)"/> 的静默四舍五入。</para>
        /// </summary>
        /// <param name="dbValue">数据库值。</param>
        /// <param name="targetType">目标类型。</param>
        public static object FromDbValue(object dbValue, Type targetType)
        {
            var valueType = dbValue.GetType();
            targetType = Nullable.GetUnderlyingType(targetType) ?? targetType;

            // 有损舍入守卫（读取侧策略：显式失败；谓词侧对称地保持原值，见 ToDbValue(object, Type)）
            if (IsLossyFractionalConversion(targetType, dbValue))
                throw new InvalidOperationException($"数据库值 '{dbValue}'（{valueType}）带非零小数部分，无法无损映射到目标类型 '{targetType}'，如需取整请在 SQL 中显式 CAST。");

            return DbValueConvert.ChangeType(dbValue, targetType);
        }

        /// <summary>
        /// 将属性值先对齐到目标列类型再转换为数据库值，对齐仅限无损形态，有损映射保持原值交存储层裁决。
        /// <para>对齐内容：表达式求值的类型提升值对齐回数值族/char 列类型（例如 char 列 == 77 比较在 int 域求值，
        /// 闭包值为 int 77，需对齐回 char 绑定；int 列 == 3.7 闭包值为 double，需对齐回 int）；弱类型集合经非泛型路径带入的字符串值按目标解析（单字符转 char、按名称解析为枚举）；
        /// 对齐后统一执行无损表示转换（枚举转底层整数、其余直通）。</para>
        /// </summary>
        /// <param name="value">属性值，不为 null（null 由 <see cref="ColumnMetadata.ConvertToDb"/> 入口统一短路为 <see cref="DBNull"/>）。</param>
        /// <param name="targetType">目标列的 .NET 基础类型（不可空，调用方已按属性的可空形式解包）。</param>
        public static object ToDbValue(object value, Type targetType)
        {
            var valueType = value.GetType();
            if (targetType != valueType && targetType != typeof(object) && valueType != typeof(object))
            {
                // 目标列为数值族或 char 且源值为数值时才对齐（表达式求值的类型提升）。例如：
                // Where(u => u.Age == 18)，u.Age 为 short，18 是 int，须对齐回 short 绑定；
                // Where(u => u.Code == 77)，u.Code 为 char，77 是 int，char 本质是 16 位整数须显式特判，不对齐则字符列静默不命中。
                if ((TypeHelper.IsNumeric(targetType, includeNullable: false) || targetType == typeof(char))
                    && TypeHelper.IsNumeric(valueType, includeNullable: false))
                {
                    // 有损舍入防护：保持原值交存储层隐式比较，与手写 SQL 语义一致
                    if (IsLossyFractionalConversion(targetType, value))
                        return value;

                    // 非零小数已被上方守卫拦截，能到达此处的小数源必为整数值，此处转换不会静默舍入
                    try
                    {
                        return Convert.ChangeType(value, targetType);
                    }
                    catch (OverflowException)
                    {
                        // 窄化超范围：保持原值，报错语义交还存储层
                        return value;
                    }
                }

                if (valueType == typeof(string))
                {
                    // 弱类型集合的字符串值对齐到 char 列。例如：
                    // var codes = new List<object> { "M" }; Where(u => codes.Contains(u.Code))，
                    // u.Code 为 char，"M" 在容器中是 string，绑定前须转为 'M' 才能与存储域比对命中
                    if (targetType == typeof(char))
                    {
                        var text = (string)value;
                        if (text.Length == 1)
                            return text[0];
                    }

                    // 弱类型集合的字符串值对齐到枚举列。例如：
                    // var statuses = new List<object> { "Draft" }; Where(u => statuses.Contains(u.Status))，
                    // u.Status 为枚举，"Draft" 在容器中是 string，按名称解析为枚举（忽略大小写）后直接转底层整数绑定，与强类型枚举值的绑定形态一致。
                    if (targetType.IsEnum)
                    {
                        try
                        {
                            var enumValue = Enum.Parse(targetType, (string)value, ignoreCase: true);
                            return Convert.ChangeType(enumValue, Enum.GetUnderlyingType(targetType));
                        }
                        catch (ArgumentException ex)
                        {
                            throw new ArgumentException($"值 '{value}' 不是枚举类型 '{targetType.Name}' 的有效成员名称，无法按名称解析（匹配忽略大小写）。", ex);
                        }
                    }
                }
            }

            // 类型对齐或对齐范围外：无损表示转换收尾（null 已在入口短路；枚举值转底层整数，其余直通）
            if (valueType.IsEnum)
                return Convert.ChangeType(value, Enum.GetUnderlyingType(valueType));

            return value;
        }

        /// <summary>
        /// 判断数值映射是否为有损舍入，目标为整数族/char 且源为小数源（double/float/decimal）带非零小数部分时返回 true。
        /// <para>读取侧（<see cref="FromDbValue"/>）此时显式抛异常，谓词侧（<see cref="ToDbValue(object, Type)"/>）保持原值交数据库隐式比较。</para>
        /// </summary>
        /// <param name="targetType">目标类型（不可空基础类型）。</param>
        /// <param name="value">源值。</param>
        private static bool IsLossyFractionalConversion(Type targetType, object value)
        {
            if (!(TypeHelper.IsInteger(targetType, includeNullable: false) || targetType == typeof(char)))
                return false;

            // 非小数源（整数装箱值等）不匹配任何分支，恒为无损
            return value switch
            {
                decimal m => m != Math.Truncate(m),
                double d => d != Math.Truncate(d),
                float f => f != Math.Truncate(f),
                _ => false,
            };
        }
    }
}
