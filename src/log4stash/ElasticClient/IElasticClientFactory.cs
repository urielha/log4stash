using log4stash.Authentication;
using log4stash.Configuration;
using log4stash.ErrorHandling;

namespace log4stash.ElasticClient
{
    public interface IElasticClientFactory
    {
        IElasticsearchClient CreateClient(IServerDataCollection servers,
            int timeout,
            bool ssl,
            bool allowSelfSignedServerCert,
            IExternalEventWriter eventWriter,
            IAuthenticationMethod authenticationMethod);
    }
}
