using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;

namespace log4stash.ElasticClient
{
    internal class RequestFactory : IRequestFactory, IIndexTemplateRequestFactory
    {
        public ElasticRequest PrepareRequest(IEnumerable<InnerBulkOperation> bulk)
        {
            var requestString = PrepareBulk(bulk);
            return new ElasticRequest(HttpMethod.Post, "_bulk", requestString);
        }

        public ElasticRequest CreatePutTemplateRequest(string templateName, string rawBody)
        {
            return CreateTemplateRequest("_template/", templateName, rawBody);
        }

        public ElasticRequest CreatePutIndexTemplateRequest(string templateName, string rawBody)
        {
            return CreateTemplateRequest("_index_template/", templateName, rawBody);
        }

        private static ElasticRequest CreateTemplateRequest(string prefix, string templateName, string rawBody)
        {
            var url = string.Concat(prefix, templateName);
            return new ElasticRequest(HttpMethod.Put, url, rawBody);
        }

        private static string PrepareBulk(IEnumerable<InnerBulkOperation> bulk)
        {
            var sb = new StringBuilder();
            foreach (var operation in bulk)
            {
                AddOperationMetadata(operation, sb);
                AddOperationDocument(operation, sb);
            }
            return sb.ToString();
        }

        private static void AddOperationMetadata(InnerBulkOperation operation, StringBuilder sb)
        {
            var indexParams = new Dictionary<string, string>(operation.IndexOperationParams)
            {
                { "_index", operation.IndexName },
            };
            if (!string.IsNullOrEmpty(operation.IndexType))
            {
                indexParams["_type"] = operation.IndexType;
            }
            var paramStrings = indexParams.Where(kv => kv.Value != null)
                .Select(kv => string.Format(@"""{0}"" : ""{1}""", kv.Key, kv.Value));
            var documentMetadata = string.Join(",", paramStrings.ToArray());
            sb.AppendFormat(@"{{ ""index"" : {{ {0} }} }}", documentMetadata);
            sb.Append("\n");
        }

        private static void AddOperationDocument(InnerBulkOperation operation, StringBuilder sb)
        {
            var json = JsonConvert.SerializeObject(operation.Document);
            sb.Append(json);
            sb.Append("\n");
        }
    }
}
