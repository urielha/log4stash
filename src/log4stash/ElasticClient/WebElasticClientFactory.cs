using log4stash.Authentication;
using log4stash.Configuration;
using log4stash.ErrorHandling;

namespace log4stash.ElasticClient
{
    public class WebElasticClientFactory : IElasticClientFactory
    {
        public IElasticsearchClient CreateClient(IServerDataCollection servers,
            int timeout,
            bool ssl,
            bool allowSelfSignedServerCert,
            IExternalEventWriter eventWriter,
            IAuthenticationMethod authenticationMethod)
        {
            return new WebElasticClient(servers, timeout, ssl, allowSelfSignedServerCert, eventWriter, authenticationMethod);
        }
    }
}
