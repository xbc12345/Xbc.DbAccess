namespace Xbc.DbAccess
{
    /// <summary>
    /// 谓词中数值列 Math 函数包裹的种类，对应 <see cref="System.Math"/> 的 <c>Abs/Floor/Ceiling</c> 静态调用。
    /// </summary>
    public enum MathFunction
    {
        /// <summary>
        /// 绝对值（C# <c>Math.Abs</c>，SQL <c>ABS(col)</c>）。
        /// </summary>
        Abs = 0,

        /// <summary>
        /// 向下取整（C# <c>Math.Floor</c>，SQL <c>FLOOR(col)</c>）。
        /// </summary>
        Floor = 1,

        /// <summary>
        /// 向上取整（C# <c>Math.Ceiling</c>，SQL <c>CEILING(col)</c>；Oracle 无 CEILING 拼写，为 <c>CEIL(col)</c>）。
        /// </summary>
        Ceiling = 2,

        /// <summary>
        /// 平方根（C# <c>Math.Sqrt</c>，SQL <c>SQRT(col)</c>）。
        /// </summary>
        Sqrt = 3,

        /// <summary>
        /// 符号（C# <c>Math.Sign</c>，SQL <c>SIGN(col)</c>，结果为 -1/0/1）。
        /// </summary>
        Sign = 4,

        /// <summary>
        /// 幂运算（C# <c>Math.Pow</c>，SQL <c>POWER(col, 指数)</c>；指数参数化，常量与闭包值同待遇）。
        /// </summary>
        Pow = 5
    }
}
