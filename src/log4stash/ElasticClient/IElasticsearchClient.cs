using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using log4stash.Authentication;
using log4stash.Configuration;

namespace log4stash
{
    public interface IElasticsearchClient : IDisposable
    {
        IServerDataCollection Servers { get; }
        bool Ssl { get; }
        bool AllowSelfSignedServerCert { get; }
        IAuthenticationMethod AuthenticationMethod { get; set; }
        void PutTemplateRaw(string templateName, string rawBody);
        Task PutTemplateRawAsync(string templateName, string rawBody);
        void PutIndexTemplateRaw(string templateName, string rawBody);
        Task PutIndexTemplateRawAsync(string templateName, string rawBody);
        void IndexBulk(IEnumerable<InnerBulkOperation> bulk);
        Task IndexBulkAsync(IEnumerable<InnerBulkOperation> bulk);
    }
}
