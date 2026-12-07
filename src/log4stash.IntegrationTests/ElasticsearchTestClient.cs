using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace log4stash.IntegrationTests
{
    public class SearchResult
    {
        public long Total { get; set; }
        public IReadOnlyList<JObject> Documents { get; set; } = Array.Empty<JObject>();
    }

    public class ApiKeyResult
    {
        public string Id { get; set; }
        public string ApiKey { get; set; }
        public string Encoded { get; set; }
    }

    public class ElasticsearchTestClient : IDisposable
    {
        private readonly HttpClient _httpClient;

        public ElasticsearchTestClient(Uri baseUri, string username = null, string password = null, bool ignoreSslErrors = false)
        {
            if (baseUri == null)
            {
                throw new ArgumentNullException(nameof(baseUri));
            }

            var handler = new HttpClientHandler();
            if (ignoreSslErrors)
            {
                handler.ServerCertificateCustomValidationCallback = (m, c, ch, e) => true;
            }

            var normalizedBaseUri = new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/");
            _httpClient = new HttpClient(handler)
            {
                BaseAddress = normalizedBaseUri
            };

            if (!string.IsNullOrEmpty(username))
            {
                var rawCredentials = $"{username}:{password ?? string.Empty}";
                var encodedCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawCredentials));
                _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", encodedCredentials);
            }
        }

        public bool IndexExists(string index)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Head, Uri.EscapeDataString(index)))
            using (var response = _httpClient.SendAsync(request).GetAwaiter().GetResult())
            {
                return response.StatusCode == HttpStatusCode.OK;
            }
        }

        public void DeleteIndex(string index)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Delete, Uri.EscapeDataString(index)))
            using (var response = _httpClient.SendAsync(request).GetAwaiter().GetResult())
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return;
                }

                EnsureSuccess(response, $"DELETE /{index}");
            }
        }

        public void RefreshIndex(string index)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, $"{Uri.EscapeDataString(index)}/_refresh"))
            using (var response = _httpClient.SendAsync(request).GetAwaiter().GetResult())
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return;
                }

                EnsureSuccess(response, $"POST /{index}/_refresh");
            }
        }

        public SearchResult Search(string index, object query = null, int size = 10)
        {
            object payload = query != null
                ? (object)new { size, query }
                : new { size };

            var jsonPayload = JsonConvert.SerializeObject(payload);
            using (var request = new HttpRequestMessage(HttpMethod.Post, $"{Uri.EscapeDataString(index)}/_search"))
            {
                request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                using (var response = _httpClient.SendAsync(request).GetAwaiter().GetResult())
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return new SearchResult
                        {
                            Total = 0,
                            Documents = Array.Empty<JObject>()
                        };
                    }

                    EnsureSuccess(response, $"POST /{index}/_search");

                    var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    var parsed = JObject.Parse(body);

                    var totalToken = parsed["hits"]?["total"];
                    long total = 0;
                    if (totalToken != null)
                    {
                        total = totalToken.Type == JTokenType.Object
                            ? totalToken["value"]?.Value<long>() ?? 0
                            : totalToken.Value<long>();
                    }

                    var documents = new List<JObject>();
                    var hits = parsed["hits"]?["hits"] as JArray;
                    if (hits != null)
                    {
                        foreach (var hit in hits)
                        {
                            if (hit["_source"] is JObject source)
                            {
                                documents.Add(source);
                            }
                        }
                    }

                    return new SearchResult
                    {
                        Total = total,
                        Documents = documents
                    };
                }
            }
        }

        public bool IndexTemplateExists(string name)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Head, $"_index_template/{Uri.EscapeDataString(name)}"))
            using (var response = _httpClient.SendAsync(request).GetAwaiter().GetResult())
            {
                return response.StatusCode == HttpStatusCode.OK;
            }
        }

        public void DeleteIndexTemplate(string name)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Delete, $"_index_template/{Uri.EscapeDataString(name)}"))
            using (var response = _httpClient.SendAsync(request).GetAwaiter().GetResult())
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return;
                }

                EnsureSuccess(response, $"DELETE /_index_template/{name}");
            }
        }

        public JObject GetIndexMapping(string index)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, $"{Uri.EscapeDataString(index)}/_mapping"))
            using (var response = _httpClient.SendAsync(request).GetAwaiter().GetResult())
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }

                EnsureSuccess(response, $"GET /{index}/_mapping");
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                return JObject.Parse(body);
            }
        }

        public ApiKeyResult CreateApiKey(string name)
        {
            var jsonPayload = JsonConvert.SerializeObject(new { name });
            using (var request = new HttpRequestMessage(HttpMethod.Post, "_security/api_key"))
            {
                request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                using (var response = _httpClient.SendAsync(request).GetAwaiter().GetResult())
                {
                    EnsureSuccess(response, "POST /_security/api_key");
                    var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    var parsed = JObject.Parse(body);
                    return new ApiKeyResult
                    {
                        Id = parsed["id"]?.Value<string>(),
                        ApiKey = parsed["api_key"]?.Value<string>(),
                        Encoded = parsed["encoded"]?.Value<string>()
                    };
                }
            }
        }

        public void Dispose()
        {
            _httpClient.Dispose();
        }

        private static void EnsureSuccess(HttpResponseMessage response, string operation)
        {
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            var body = response.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            throw new HttpRequestException(
                $"Elasticsearch request '{operation}' failed with status {(int)response.StatusCode} ({response.StatusCode}): {body}");
        }
    }
}
