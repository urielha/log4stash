using System.Net.Http;

namespace log4stash.ElasticClient
{
    internal sealed class ElasticRequest
    {
        public HttpMethod Method { get; }
        public string RelativeUrl { get; }
        public string Body { get; }

        public ElasticRequest(HttpMethod method, string relativeUrl, string body)
        {
            Method = method;
            RelativeUrl = relativeUrl;
            Body = body ?? string.Empty;
        }
    }
}
