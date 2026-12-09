using System.Net;

namespace log4stash.ElasticClient
{
    internal sealed class ElasticResponse
    {
        public HttpStatusCode StatusCode { get; }
        public string Content { get; }

        public ElasticResponse(HttpStatusCode statusCode, string content)
        {
            StatusCode = statusCode;
            Content = content ?? string.Empty;
        }
    }
}
