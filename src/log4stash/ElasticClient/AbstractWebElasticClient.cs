using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using log4stash.Authentication;
using log4stash.Configuration;

namespace log4stash
{
    public abstract class AbstractWebElasticClient : IElasticsearchClient, IIndexTemplateClient
    {
        public IServerDataCollection Servers { get; private set; }
        public int Timeout { get; private set; }
        public bool Ssl { get; private set; }
        public bool AllowSelfSignedServerCert { get; private set; }
        public IAuthenticationMethod AuthenticationMethod { get; set; }
        public string Url { get { return GetServerUrl(); } }

        protected AbstractWebElasticClient(IServerDataCollection servers,
            int timeout,
            bool ssl,
            bool allowSelfSignedServerCert,
            IAuthenticationMethod authenticationMethod)
        {
            Servers = servers;
            Timeout = timeout;

            // SSL related properties
            Ssl = ssl;
            AllowSelfSignedServerCert = allowSelfSignedServerCert;
            AuthenticationMethod = authenticationMethod;
        }

        public abstract void PutTemplateRaw(string templateName, string rawBody);
        public virtual void PutIndexTemplateRaw(string templateName, string rawBody)
        {
            throw new NotSupportedException("Composable index templates are not supported by this Elasticsearch client.");
        }
        public abstract Task PutTemplateRawAsync(string templateName, string rawBody);
        public abstract void IndexBulk(IEnumerable<InnerBulkOperation> bulk);
        public abstract Task IndexBulkAsync(IEnumerable<InnerBulkOperation> bulk);
        public abstract void Dispose();

        protected string GetServerUrl()
        {
            return GetServerUrl(Servers.GetRandomServerData());
        }

        protected string GetServerUrl(IServerData serverData)
        {
            var cleanPath = serverData.Path?.Trim('/');
            var pathSegment = string.IsNullOrEmpty(cleanPath) ? string.Empty : "/" + cleanPath;
            return string.Format("{0}://{1}:{2}{3}/", Ssl ? "https" : "http", serverData.Address, serverData.Port, pathSegment);
        }
    }
}
