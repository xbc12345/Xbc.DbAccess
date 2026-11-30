using System.Diagnostics;

namespace Xbc.DbAccess.Common
{
    /// <summary>
    /// 基于 <see cref="Stopwatch"/> 的高精度时钟，不受系统时间调整影响。各组件共用同一时钟源，时间戳可相互比较。
    /// </summary>
    internal static class StopwatchClock
    {
        private static readonly Stopwatch stopwatch = Stopwatch.StartNew();

        /// <summary>
        /// 当前已流逝的时钟刻度数。
        /// </summary>
        public static long ElapsedTicks => stopwatch.ElapsedTicks;

        /// <summary>
        /// 时钟频率（每秒刻度数）。
        /// </summary>
        public static long Frequency => Stopwatch.Frequency;

        /// <summary>
        /// 根据起止刻度计算时长。Stopwatch 刻度频率不一定等于 <see cref="TimeSpan.TicksPerSecond"/>，需按比例换算。
        /// </summary>
        /// <param name="startTicks">起始刻度。</param>
        /// <param name="endTicks">结束刻度。</param>
        /// <returns>时长。</returns>
        public static TimeSpan GetDuration(long startTicks, long endTicks)
        {
            var delta = endTicks - startTicks;
            var ticks = (long)(delta * (double)TimeSpan.TicksPerSecond / Frequency);
            return TimeSpan.FromTicks(ticks);
        }

        /// <summary>
        /// 计算从指定起始刻度到当前的时长。
        /// </summary>
        /// <param name="startTicks">起始刻度。</param>
        /// <returns>时长。</returns>
        public static TimeSpan GetDurationFrom(long startTicks)
        {
            return GetDuration(startTicks, stopwatch.ElapsedTicks);
        }
    }
}
