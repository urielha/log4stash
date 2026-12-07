using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using log4stash.ElasticClient;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using RestSharp;

namespace log4stash.UnitTests
{
    [TestFixture]
    public class RequestFactoryTests
    {
        private RequestFactory _factory;

        [SetUp]
        public void Setup()
        {
            _factory = new RequestFactory();
        }

        private static string GetBodyValue(IRestRequest request, out string contentType)
        {
            var bodyParam = request.Parameters.Single(p => p.Type == ParameterType.RequestBody);
            contentType = bodyParam.Name;
            return bodyParam.Value.ToString();
        }

        [Test]
        public void PrepareRequest_SingleItemWithoutIndexType_CreatesPostBulkNdjsonOmittingType()
        {
            var bulk = new[]
            {
                new InnerBulkOperation
                {
                    IndexName = "logs-2026",
                    IndexType = null,
                    IndexOperationParams = new Dictionary<string, string>(),
                    Document = new Dictionary<string, object> { { "message", "hello" } }
                }
            };

            var request = _factory.PrepareRequest(bulk);

            request.Resource.Should().Be("_bulk");
            request.Method.Should().Be(Method.POST);

            var body = GetBodyValue(request, out var contentType);
            contentType.Should().Be("application/json");
            body.Should().EndWith("\n");
            var lines = body.Split('\n');
            lines.Should().HaveCount(3);
            lines[2].Should().BeEmpty();

            var meta = JObject.Parse(lines[0]);
            meta["index"]["_index"].Value<string>().Should().Be("logs-2026");
            meta["index"]["_type"].Should().BeNull();

            var doc = JObject.Parse(lines[1]);
            doc["message"].Value<string>().Should().Be("hello");
        }

        [Test]
        public void PrepareRequest_EmptyIndexType_OmitsTypeField()
        {
            var bulk = new[]
            {
                new InnerBulkOperation
                {
                    IndexName = "logs-2026",
                    IndexType = string.Empty,
                    IndexOperationParams = new Dictionary<string, string>(),
                    Document = new { level = "INFO" }
                }
            };

            var request = _factory.PrepareRequest(bulk);
            var lines = GetBodyValue(request, out _).Split('\n');

            var meta = JObject.Parse(lines[0]);
            meta["index"]["_type"].Should().BeNull();
        }

        [Test]
        public void PrepareRequest_WithIndexTypeAndOperationParams_IncludesNonNullParamsAndFiltersNulls()
        {
            var bulk = new[]
            {
                new InnerBulkOperation
                {
                    IndexName = "logs-2026",
                    IndexType = "LogEvent",
                    IndexOperationParams = new Dictionary<string, string>
                    {
                        { "_id", "doc-1" },
                        { "_routing", "shard-a" },
                        { "pipeline", null }
                    },
                    Document = new { message = "with params" }
                }
            };

            var request = _factory.PrepareRequest(bulk);
            var body = GetBodyValue(request, out _);
            var lines = body.Split('\n');

            var meta = JObject.Parse(lines[0]);
            meta["index"]["_index"].Value<string>().Should().Be("logs-2026");
            meta["index"]["_type"].Value<string>().Should().Be("LogEvent");
            meta["index"]["_id"].Value<string>().Should().Be("doc-1");
            meta["index"]["_routing"].Value<string>().Should().Be("shard-a");
            meta["index"]["pipeline"].Should().BeNull();
        }

        [Test]
        public void PrepareRequest_MultipleItems_ProducesValidNdjsonEndingWithNewline()
        {
            var bulk = new[]
            {
                new InnerBulkOperation
                {
                    IndexName = "logs-1",
                    IndexType = null,
                    IndexOperationParams = new Dictionary<string, string>(),
                    Document = new { seq = 1 }
                },
                new InnerBulkOperation
                {
                    IndexName = "logs-2",
                    IndexType = "_doc",
                    IndexOperationParams = new Dictionary<string, string> { { "_id", "2" } },
                    Document = new { seq = 2 }
                }
            };

            var request = _factory.PrepareRequest(bulk);
            var body = GetBodyValue(request, out _);

            body.Should().EndWith("\n");
            var lines = body.Split('\n');
            lines.Should().HaveCount(5);
            lines[4].Should().BeEmpty();

            JObject.Parse(lines[0])["index"]["_index"].Value<string>().Should().Be("logs-1");
            JObject.Parse(lines[1])["seq"].Value<int>().Should().Be(1);
            JObject.Parse(lines[2])["index"]["_index"].Value<string>().Should().Be("logs-2");
            JObject.Parse(lines[2])["index"]["_type"].Value<string>().Should().Be("_doc");
            JObject.Parse(lines[2])["index"]["_id"].Value<string>().Should().Be("2");
            JObject.Parse(lines[3])["seq"].Value<int>().Should().Be(2);
        }

        [Test]
        public void CreatePutTemplateRequest_TwoArgs_UsesLegacyTemplateEndpoint()
        {
            const string rawBody = "{\"index_patterns\":[\"logs-*\"]}";

            var request = _factory.CreatePutTemplateRequest("my-template", rawBody);

            request.Resource.Should().Be("_template/my-template");
            request.Method.Should().Be(Method.PUT);
            var body = GetBodyValue(request, out var contentType);
            contentType.Should().Be("application/json");
            body.Should().Be(rawBody);
        }

        [Test]
        public void CreatePutTemplateRequest_ThreeArgsFalse_UsesLegacyTemplateEndpoint()
        {
            const string rawBody = "{\"index_patterns\":[\"logs-*\"]}";

            var request = _factory.CreatePutTemplateRequest("my-template", rawBody, false);

            request.Resource.Should().Be("_template/my-template");
            request.Method.Should().Be(Method.PUT);
            var body = GetBodyValue(request, out var contentType);
            contentType.Should().Be("application/json");
            body.Should().Be(rawBody);
        }

        [Test]
        public void CreatePutTemplateRequest_ThreeArgsTrue_UsesIndexTemplateEndpoint()
        {
            const string rawBody = "{\"index_patterns\":[\"logs-*\"]}";

            var request = _factory.CreatePutTemplateRequest("my-template", rawBody, true);

            request.Resource.Should().Be("_index_template/my-template");
            request.Method.Should().Be(Method.PUT);
            var body = GetBodyValue(request, out var contentType);
            contentType.Should().Be("application/json");
            body.Should().Be(rawBody);
        }
    }
}
