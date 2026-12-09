using System.Collections.Generic;

namespace log4stash.ElasticClient
{
    internal interface IRequestFactory
    {
        ElasticRequest PrepareRequest(IEnumerable<InnerBulkOperation> bulk);
        ElasticRequest CreatePutTemplateRequest(string templateName, string rawBody);
        ElasticRequest CreatePutIndexTemplateRequest(string templateName, string rawBody);
    }
}
