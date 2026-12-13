using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace MyFirstAiChat.Service
{
    public sealed class QdrantVectorStore
    {
        private const int UpsertBatchSize = 64;

        private readonly HttpClient _httpClient;
        private readonly string _collectionName;
        private readonly int _vectorSize;
        private readonly string? _apiKey;

        public QdrantVectorStore(HttpClient httpClient, IConfiguration configuration)
        {
            _httpClient = httpClient;
            _collectionName = configuration["Qdrant:Collection"] ?? "documents";
            _vectorSize = configuration.GetValue("Qdrant:VectorSize", 3072);
            _apiKey = configuration["Qdrant:ApiKey"];

            var qdrantUrl = configuration["Qdrant:Url"] ?? "http://localhost:6333";
            _httpClient.BaseAddress = new Uri(qdrantUrl.TrimEnd('/') + "/");
        }

        public async Task UpsertAsync(
            IReadOnlyList<QdrantPointInput> points,
            CancellationToken cancellationToken)
        {
            await EnsureCollectionAsync(cancellationToken);

            foreach (var batch in points.Chunk(UpsertBatchSize))
            {
                if (batch.Any(point => point.Vector.Length != _vectorSize))
                {
                    throw new InvalidOperationException(
                        $"Embedding size does not match Qdrant collection size ({_vectorSize}).");
                }

                var requestBody = new
                {
                    points = batch.Select(point => new
                    {
                        id = point.Id,
                        vector = point.Vector,
                        payload = new
                        {
                            document_id = point.DocumentId,
                            file_name = point.FileName,
                            chunk_index = point.ChunkIndex,
                            text = point.Text
                        }
                    })
                };

                using var request = CreateRequest(
                    HttpMethod.Put,
                    $"collections/{Uri.EscapeDataString(_collectionName)}/points?wait=true",
                    JsonContent.Create(requestBody));
                using var response = await _httpClient.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
            }
        }

        public async Task<IReadOnlyList<QdrantSearchHit>> SearchAsync(
            float[] vector,
            int limit,
            CancellationToken cancellationToken)
        {
            if (vector.Length != _vectorSize)
            {
                throw new InvalidOperationException(
                    $"Embedding size does not match Qdrant collection size ({_vectorSize}).");
            }

            await EnsureCollectionAsync(cancellationToken);

            var requestBody = new
            {
                vector,
                limit,
                with_payload = true
            };

            using var request = CreateRequest(
                HttpMethod.Post,
                $"collections/{Uri.EscapeDataString(_collectionName)}/points/search",
                JsonContent.Create(requestBody));
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var json = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken);

            if (!json.RootElement.TryGetProperty("result", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<QdrantSearchHit>();
            }

            return results.EnumerateArray().Select(result =>
            {
                var payload = result.GetProperty("payload");
                return new QdrantSearchHit(
                    payload.GetProperty("document_id").GetString() ?? string.Empty,
                    payload.GetProperty("file_name").GetString() ?? string.Empty,
                    payload.GetProperty("chunk_index").GetInt32(),
                    payload.GetProperty("text").GetString() ?? string.Empty,
                    result.GetProperty("score").GetSingle());
            }).ToArray();
        }

        private async Task EnsureCollectionAsync(CancellationToken cancellationToken)
        {
            var collectionPath = $"collections/{Uri.EscapeDataString(_collectionName)}";
            using var getRequest = CreateRequest(HttpMethod.Get, collectionPath);
            using var getResponse = await _httpClient.SendAsync(getRequest, cancellationToken);

            if (getResponse.IsSuccessStatusCode)
            {
                return;
            }

            if (getResponse.StatusCode != HttpStatusCode.NotFound)
            {
                getResponse.EnsureSuccessStatusCode();
            }

            using var createRequest = CreateRequest(
                HttpMethod.Put,
                collectionPath,
                JsonContent.Create(new
                {
                    vectors = new
                    {
                        size = _vectorSize,
                        distance = "Cosine"
                    }
                }));
            using var createResponse = await _httpClient.SendAsync(createRequest, cancellationToken);

            if (createResponse.StatusCode != HttpStatusCode.Conflict)
            {
                createResponse.EnsureSuccessStatusCode();
            }
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string path, HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, path) { Content = content };
            if (!string.IsNullOrWhiteSpace(_apiKey))
            {
                request.Headers.Add("api-key", _apiKey);
            }

            return request;
        }
    }

    public sealed record QdrantPointInput(
        Guid Id,
        float[] Vector,
        string DocumentId,
        string FileName,
        int ChunkIndex,
        string Text);

    public sealed record QdrantSearchHit(
        string DocumentId,
        string FileName,
        int ChunkIndex,
        string Text,
        float Score);
}