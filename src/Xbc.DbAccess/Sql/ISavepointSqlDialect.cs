namespace Xbc.DbAccess
{
    /// <summary>
    /// 保存点 SQL 方言接口，生成保存点的创建/回滚/释放语句。
    /// </summary>
    internal interface ISavepointSqlDialect
    {
        /// <summary>
        /// 是否支持保存点。
        /// </summary>
        bool IsSavepointSupported { get; }

        /// <summary>
        /// 是否支持手动释放保存点。
        /// </summary>
        bool IsReleaseSavepointSupported { get; }

        /// <summary>
        /// 创建保存点。
        /// </summary>
        string CreateSavepoint(string savepointName);

        /// <summary>
        /// 回滚到保存点。
        /// </summary>
        string RollbackToSavepoint(string savepointName);

        /// <summary>
        /// 释放保存点。
        /// </summary>
        string ReleaseSavepoint(string savepointName);
    }
}
