using RestSharp;

namespace log4stash.ElasticClient
{
    public interface IIndexTemplateRequestFactory
    {
        IRestRequest CreatePutIndexTemplateRequest(string templateName, string rawBody);
    }
}
