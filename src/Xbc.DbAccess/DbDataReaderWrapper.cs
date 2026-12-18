using System.Collections;
using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据读取器包装类，绑定读取器、命令与连接的释放链，防止只释放读取器导致连接泄漏。
    /// </summary>
#if !NETFRAMEWORK
    internal class DbDataReaderWrapper : DbDataReader, IDbColumnSchemaGenerator
#else
    internal class DbDataReaderWrapper : DbDataReader
#endif
    {
        private readonly DisposableState disposableState = new DisposableState();
        private readonly DbDataReader innerDataReader;
        private readonly DbConnection innerConnection;
        private readonly DbCommand innerCommand;
        private readonly bool manageConnection;

        /// <inheritdoc/>
        public override int Depth => innerDataReader.Depth;

        /// <inheritdoc/>
        public override int FieldCount => innerDataReader.FieldCount;

        /// <inheritdoc/>
        public override bool HasRows => innerDataReader.HasRows;

        /// <inheritdoc/>
        public override bool IsClosed => innerDataReader.IsClosed;

        /// <inheritdoc/>
        public override int RecordsAffected => innerDataReader.RecordsAffected;

        /// <inheritdoc/>
        public override object this[string name] => innerDataReader[name];

        /// <inheritdoc/>
        public override object this[int ordinal] => innerDataReader[ordinal];

        internal DbDataReaderWrapper(DbDataReader innerDataReader, DbConnection innerConnection, bool manageConnection)
            : this(innerDataReader, innerConnection, null, manageConnection)
        {
        }

        internal DbDataReaderWrapper(DbDataReader innerDataReader, DbConnection innerConnection, DbCommand innerCommand, bool manageConnection)
        {
            this.innerDataReader = innerDataReader;
            this.innerConnection = innerConnection;
            this.innerCommand = innerCommand;
            this.manageConnection = manageConnection;
        }

        /// <inheritdoc/>
        public override void Close()
        {
            if (innerDataReader.IsClosed)
                return;

            innerDataReader.Close();
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (!disposableState.TryDispose())
                return;

            // 关闭与释放读取器抛异常时仅记录日志，不让异常跳过后续命令与连接的释放（连接泄漏比关闭失败更严重）
            if (disposing)
            {
                if (!innerDataReader.IsClosed)
                {
                    try
                    {
                        Close();
                    }
                    catch (Exception ex)
                    {
                        DbAccessDiagnosticLog.Error(nameof(DbDataReaderWrapper), "关闭数据读取器时发生异常：{Exception}。", ex);
                    }
                }

                try
                {
                    innerDataReader.Dispose();
                }
                catch (Exception ex)
                {
                    DbAccessDiagnosticLog.Error(nameof(DbDataReaderWrapper), "释放数据读取器时发生异常：{Exception}。", ex);
                }

                // 清空参数解除集合归属（多数驱动 Dispose 不解除），调用方持有的参数可再次提交执行
                if (innerCommand != null)
                {
                    try
                    {
                        innerCommand.Parameters.Clear();
                        innerCommand.Dispose();
                    }
                    catch (Exception ex)
                    {
                        DbAccessDiagnosticLog.Error(nameof(DbDataReaderWrapper), "释放命令时发生异常：{Exception}。", ex);
                    }
                }

                // 连接释放异常由连接包装器内部处理
                if (manageConnection)
                    innerConnection.Dispose();
            }

            base.Dispose(disposing);
        }

        /// <inheritdoc/>
        public override DataTable GetSchemaTable() => innerDataReader.GetSchemaTable();

        /// <inheritdoc/>
        public override string GetDataTypeName(int ordinal) => innerDataReader.GetDataTypeName(ordinal);

        /// <inheritdoc/>
        public override IEnumerator GetEnumerator() => innerDataReader.GetEnumerator();

        /// <inheritdoc/>
        public override Type GetFieldType(int ordinal) => innerDataReader.GetFieldType(ordinal);

        /// <inheritdoc/>
        public override string GetName(int ordinal) => innerDataReader.GetName(ordinal);

        /// <inheritdoc/>
        public override int GetOrdinal(string name) => innerDataReader.GetOrdinal(name);

        /// <inheritdoc/>
        public override bool GetBoolean(int ordinal) => innerDataReader.GetBoolean(ordinal);

        /// <inheritdoc/>
        public override byte GetByte(int ordinal) => innerDataReader.GetByte(ordinal);

        /// <inheritdoc/>
        public override long GetBytes(int ordinal, long dataOffset, byte[] buffer, int bufferOffset, int length) => innerDataReader.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);

        /// <inheritdoc/>
        public override char GetChar(int ordinal) => innerDataReader.GetChar(ordinal);

        /// <inheritdoc/>
        public override long GetChars(int ordinal, long dataOffset, char[] buffer, int bufferOffset, int length) => innerDataReader.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);

        /// <inheritdoc/>
        public override DateTime GetDateTime(int ordinal) => innerDataReader.GetDateTime(ordinal);

        /// <inheritdoc/>
        public override decimal GetDecimal(int ordinal) => innerDataReader.GetDecimal(ordinal);

        /// <inheritdoc/>
        public override double GetDouble(int ordinal) => innerDataReader.GetDouble(ordinal);

        /// <inheritdoc/>
        public override float GetFloat(int ordinal) => innerDataReader.GetFloat(ordinal);

        /// <inheritdoc/>
        public override Guid GetGuid(int ordinal) => innerDataReader.GetGuid(ordinal);

        /// <inheritdoc/>
        public override short GetInt16(int ordinal) => innerDataReader.GetInt16(ordinal);

        /// <inheritdoc/>
        public override int GetInt32(int ordinal) => innerDataReader.GetInt32(ordinal);

        /// <inheritdoc/>
        public override long GetInt64(int ordinal) => innerDataReader.GetInt64(ordinal);

        /// <inheritdoc/>
        public override string GetString(int ordinal) => innerDataReader.GetString(ordinal);

        /// <inheritdoc/>
        public override object GetValue(int ordinal) => innerDataReader.GetValue(ordinal);

        /// <inheritdoc/>
        public override int GetValues(object[] values) => innerDataReader.GetValues(values);

        /// <inheritdoc/>
        public override bool IsDBNull(int ordinal) => innerDataReader.IsDBNull(ordinal);

        /// <inheritdoc/>
        public override bool NextResult() => innerDataReader.NextResult();

        /// <inheritdoc/>
        public override bool Read() => innerDataReader.Read();

        /// <inheritdoc/>
        public override Task<bool> ReadAsync(CancellationToken cancellationToken) => innerDataReader.ReadAsync(cancellationToken);

        /// <inheritdoc/>
        public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => innerDataReader.NextResultAsync(cancellationToken);

        /// <inheritdoc/>
        public override Type GetProviderSpecificFieldType(int ordinal) => innerDataReader.GetProviderSpecificFieldType(ordinal);

        /// <inheritdoc/>
        public override object GetProviderSpecificValue(int ordinal) => innerDataReader.GetProviderSpecificValue(ordinal);

        /// <inheritdoc/>
        public override int GetProviderSpecificValues(object[] values) => innerDataReader.GetProviderSpecificValues(values);

        /// <inheritdoc/>
        public override Stream GetStream(int ordinal) => innerDataReader.GetStream(ordinal);

        /// <inheritdoc/>
        public override TextReader GetTextReader(int ordinal) => innerDataReader.GetTextReader(ordinal);

        /// <inheritdoc/>
        public override T GetFieldValue<T>(int ordinal) => innerDataReader.GetFieldValue<T>(ordinal);

        /// <inheritdoc/>
        public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken) => innerDataReader.GetFieldValueAsync<T>(ordinal, cancellationToken);

        /// <inheritdoc/>
        public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken) => innerDataReader.IsDBNullAsync(ordinal, cancellationToken);

        /// <inheritdoc/>
        public override int VisibleFieldCount => innerDataReader.VisibleFieldCount;

#if !NETFRAMEWORK
        /// <inheritdoc/>
        public ReadOnlyCollection<DbColumn> GetColumnSchema() => innerDataReader.GetColumnSchema();
#endif
    }
}
