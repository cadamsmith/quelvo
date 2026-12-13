#nullable disable

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.WindowsAzure.Storage;
using Microsoft.WindowsAzure.Storage.Blob;
using Microsoft.WindowsAzure.Storage.Table;

namespace Harbour.Ledger
{
    /// <summary>
    /// The WindowsAzure.Storage calls that only its .NET Framework build had (ADR 0211), over the async calls that
    /// .NET 10 has. Each sync call blocks a thread while it waits.
    /// </summary>
    internal static class AzureStorageSync
    {
        public static TableResult Execute(this CloudTable table, TableOperation operation, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>
            table.ExecuteAsync(operation, requestOptions, operationContext).GetAwaiter().GetResult();

        public static IList<TableResult> ExecuteBatch(this CloudTable table, TableBatchOperation batch, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>
            table.ExecuteBatchAsync(batch, requestOptions, operationContext).GetAwaiter().GetResult();

        /// <summary>Reads segment after segment as they are enumerated, and stops at the query's Take count.</summary>
        public static IEnumerable<T> ExecuteQuery<T>(this CloudTable table, TableQuery<T> query, TableRequestOptions requestOptions = null, OperationContext operationContext = null)
            where T : ITableEntity, new()
        {
            var returned = 0;
            TableContinuationToken token = null;
            do
            {
                var segment = table.ExecuteQuerySegmentedAsync(query, token, requestOptions, operationContext).GetAwaiter().GetResult();
                foreach (var entity in segment.Results)
                {
                    if (query.TakeCount is { } take && returned >= take)
                    {
                        yield break;
                    }

                    returned++;
                    yield return entity;
                }

                token = segment.ContinuationToken;
            }
            while (token != null);
        }

        /// <summary>Reads segment after segment as they are enumerated, and stops at the query's Take count.</summary>
        public static IEnumerable<DynamicTableEntity> ExecuteQuery(this CloudTable table, TableQuery query, TableRequestOptions requestOptions = null, OperationContext operationContext = null)
        {
            var returned = 0;
            TableContinuationToken token = null;
            do
            {
                var segment = table.ExecuteQuerySegmentedAsync(query, token, requestOptions, operationContext).GetAwaiter().GetResult();
                foreach (var entity in segment.Results)
                {
                    if (query.TakeCount is { } take && returned >= take)
                    {
                        yield break;
                    }

                    returned++;
                    yield return entity;
                }

                token = segment.ContinuationToken;
            }
            while (token != null);
        }

        public static bool CreateIfNotExists(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>
            table.CreateIfNotExistsAsync(requestOptions, operationContext).GetAwaiter().GetResult();

        public static bool DeleteIfExists(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>
            table.DeleteIfExistsAsync(requestOptions, operationContext).GetAwaiter().GetResult();

        public static bool Exists(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>
            table.ExistsAsync(requestOptions, operationContext).GetAwaiter().GetResult();

        public static void Create(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>
            table.CreateAsync(requestOptions, operationContext).GetAwaiter().GetResult();

        public static void Delete(this CloudTable table, TableRequestOptions requestOptions = null, OperationContext operationContext = null) =>
            table.DeleteAsync(requestOptions, operationContext).GetAwaiter().GetResult();

        /// <summary>Was SnapshotAsync(CancellationToken), which the .NET Standard build has only with every argument.</summary>
        public static Task<CloudBlob> SnapshotAsync(this CloudBlob blob, CancellationToken cancellationToken) =>
            blob.SnapshotAsync(null, null, null, null, cancellationToken);
    }
}
