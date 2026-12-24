using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Minio;
using Minio.DataModel.Args;

namespace CarbonFootprint.Infrastructure.Evidence;

/// <summary>Lists and deletes evidence objects with operator credentials; never registered for the web application.</summary>
public sealed class S3EvidenceObjectCatalogue : IEvidenceObjectCatalogue, IDisposable
{
    public const string OperatorSectionName = "ObjectStorageOperator";
    private readonly HttpClient _http;
    private readonly IMinioClient _client;
    private readonly string _bucket;

    public S3EvidenceObjectCatalogue(IConfiguration configuration, HttpMessageHandler? transport = null)
    {
        var options = configuration.GetSection(ObjectStorageOptions.SectionName).Get<ObjectStorageOptions>() ?? new();
        var accessKey = configuration[$"{OperatorSectionName}:AccessKey"];
        var secretKey = configuration[$"{OperatorSectionName}:SecretKey"];
        if (string.IsNullOrWhiteSpace(accessKey) || string.IsNullOrWhiteSpace(secretKey) || accessKey == options.AccessKey)
        {
            throw new OrphanEvidenceCleanupException(
                $"必須以 {OperatorSectionName}:AccessKey 與 {OperatorSectionName}:SecretKey 提供與應用程式身分不同的操作人員憑證。");
        }

        options.AccessKey = accessKey;
        options.SecretKey = secretKey;
        _bucket = options.Bucket;
        _http = new HttpClient(new CompleteResponseHandler(transport ?? new HttpClientHandler()));
        _client = EvidenceStorageService.CreateMinioClient(options, _http);
    }

    public async IAsyncEnumerable<StoredObject> ListAsync(
        string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var args = new ListObjectsArgs().WithBucket(_bucket).WithPrefix(prefix).WithRecursive(true);
        await foreach (var item in _client.ListObjectsEnumAsync(args, cancellationToken))
        {
            yield return new StoredObject(
                item.Key,
                DateTimeOffset.TryParse(item.LastModified, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var modified)
                    ? modified
                    : null);
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        _client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(_bucket).WithObject(key), cancellationToken);

    public void Dispose()
    {
        _client.Dispose();
        _http.Dispose();
    }

    /// <summary>Rejects error statuses and listing pages that are truncated without a continuation token.</summary>
    private sealed class CompleteResponseHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (request.Method == HttpMethod.Get)
            {
                var root = XDocument.Load(new MemoryStream(await response.Content.ReadAsByteArrayAsync(cancellationToken))).Root!;
                string? Value(string name) => root.Element(root.Name.Namespace + name)?.Value;
                if (root.Name.LocalName != "ListBucketResult"
                    || !bool.TryParse(Value("IsTruncated"), out var truncated)
                    || (truncated && string.IsNullOrEmpty(Value("NextContinuationToken"))))
                {
                    throw new OrphanEvidenceCleanupException("物件儲存回傳不完整的清單。");
                }
            }

            return response;
        }
    }
}
