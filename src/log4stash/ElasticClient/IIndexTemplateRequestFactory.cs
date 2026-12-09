namespace log4stash.ElasticClient
{
    internal interface IIndexTemplateRequestFactory
    {
        ElasticRequest CreatePutIndexTemplateRequest(string templateName, string rawBody);
    }
}
