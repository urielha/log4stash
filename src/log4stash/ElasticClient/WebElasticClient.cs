using System;
using System.Collections.Generic;
#if NET
using System.IO;
#endif
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using log4stash.Authentication;
using log4stash.Configuration;
using log4stash.ElasticClient;
using log4stash.ErrorHandling;

namespace log4stash
{
    public class WebElasticClient : AbstractWebElasticClient
    {
        internal const string JsonContentType = "application/json";

        private readonly HttpClient _httpClient;
        private readonly IRequestFactory _requestFactory;
        private readonly IResponseValidator _responseValidator;
        private readonly IExternalEventWriter _eventWriter;
        private readonly object _lifecycleLock = new object();
        private readonly ManualResetEventSlim _drained = new ManualResetEventSlim(true);
        private int _inFlight;
        private bool _disposed;
        private bool _disposeWaitFinished;

        internal TimeSpan HttpTimeout => _httpClient.Timeout;

        public WebElasticClient(IServerDataCollection servers, int timeout, IExternalEventWriter eventWriter)
            : this(servers, timeout, false, false, eventWriter, new AuthenticationMethodChooser(eventWriter))
        {
        }

        public WebElasticClient(IServerDataCollection servers,
            int timeout,
            bool ssl,
            bool allowSelfSignedServerCert,
            IExternalEventWriter eventWriter,
            IAuthenticationMethod authenticationMethod)
            : this(servers, timeout, ssl, allowSelfSignedServerCert, authenticationMethod,
                CreateHandler(ssl, allowSelfSignedServerCert, servers),
                new RequestFactory(), new ResponseValidator(), eventWriter)
        {
        }

        internal WebElasticClient(IServerDataCollection servers, int timeout,
            bool ssl, bool allowSelfSignedServerCert, IAuthenticationMethod authenticationMethod,
            HttpMessageHandler handler, IRequestFactory requestFactory,
            IResponseValidator responseValidator, IExternalEventWriter eventWriter)
            : base(servers, timeout, ssl, allowSelfSignedServerCert, authenticationMethod)
        {
            _requestFactory = requestFactory;
            _eventWriter = eventWriter;
            _responseValidator = responseValidator;
            _httpClient = new HttpClient(handler, disposeHandler: true);
            _httpClient.DefaultRequestHeaders.ExpectContinue = false;
            if (timeout > 0)
            {
                _httpClient.Timeout = TimeSpan.FromMilliseconds(timeout);
            }
            else if (timeout == System.Threading.Timeout.Infinite)
            {
                _httpClient.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            }
        }

        internal static HttpMessageHandler CreateHandler(bool ssl, bool allowSelfSignedServerCert, IServerDataCollection servers)
        {
#if NET
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            };
            if (ssl && allowSelfSignedServerCert)
            {
                handler.SslOptions.RemoteCertificateValidationCallback =
                    (sender, certificate, chain, sslPolicyErrors) =>
                        ValidateSelfSignedServerCert(certificate, sslPolicyErrors, servers);
            }
            return handler;
#else
            var handler = new HttpClientHandler();
            if (ssl && allowSelfSignedServerCert)
            {
                handler.ServerCertificateCustomValidationCallback =
                    (request, certificate, chain, sslPolicyErrors) =>
                        ValidateSelfSignedServerCert(certificate, sslPolicyErrors, servers);
            }
            return handler;
#endif
        }

        internal static bool ValidateSelfSignedServerCert(
            X509Certificate certificate,
            SslPolicyErrors sslPolicyErrors,
            IServerDataCollection servers)
        {
            if (sslPolicyErrors == SslPolicyErrors.None)
                return true;

            var certificate2 = certificate as X509Certificate2;
            if (certificate2 == null)
                return false;

            string subjectCn = certificate2.GetNameInfo(X509NameType.DnsName, false);
            string issuerCn = certificate2.GetNameInfo(X509NameType.DnsName, true);
            var serverAddresses = servers.Select(s => s.Address);
            return serverAddresses.Contains(subjectCn) && subjectCn != null && subjectCn.Equals(issuerCn);
        }

        public override void PutTemplateRaw(string templateName, string rawBody)
        {
            ExecuteRequest(() => _requestFactory.CreatePutTemplateRequest(templateName, rawBody));
        }

        public override void PutIndexTemplateRaw(string templateName, string rawBody)
        {
            ExecuteRequest(() => _requestFactory.CreatePutIndexTemplateRequest(templateName, rawBody));
        }

        public override Task PutIndexTemplateRawAsync(string templateName, string rawBody)
        {
            return ExecuteRequestAsync(() => _requestFactory.CreatePutIndexTemplateRequest(templateName, rawBody));
        }

        public override Task PutTemplateRawAsync(string templateName, string rawBody)
        {
            return ExecuteRequestAsync(() => _requestFactory.CreatePutTemplateRequest(templateName, rawBody));
        }

        public override void IndexBulk(IEnumerable<InnerBulkOperation> bulk)
        {
            ExecuteRequest(() => _requestFactory.PrepareRequest(bulk));
        }

        public override Task IndexBulkAsync(IEnumerable<InnerBulkOperation> bulk)
        {
            return ExecuteRequestAsync(() => _requestFactory.PrepareRequest(bulk));
        }

        private HttpRequestMessage CreateHttpRequestMessage(ElasticRequest request)
        {
            var requestUri = new Uri(new Uri(GetServerUrl()), request.RelativeUrl.TrimStart('/'));
            var httpRequest = new HttpRequestMessage(request.Method, requestUri);
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(request.Body));
            content.Headers.ContentType = new MediaTypeHeaderValue(JsonContentType);
            httpRequest.Content = content;
            AuthenticationMethod?.Authenticate(httpRequest, request.Body);
            return httpRequest;
        }

        private ElasticResponse Send(ElasticRequest request)
        {
#if NET
            using (var httpRequest = CreateHttpRequestMessage(request))
            using (var response = _httpClient.Send(httpRequest))
            using (var stream = response.Content.ReadAsStream())
            using (var reader = new StreamReader(stream))
            {
                var content = reader.ReadToEnd();
                return new ElasticResponse(response.StatusCode, content);
            }
#else
            return Task.Run(() => SendAsync(request)).GetAwaiter().GetResult();
#endif
        }

        private async Task<ElasticResponse> SendAsync(ElasticRequest request)
        {
            using (var httpRequest = CreateHttpRequestMessage(request))
            using (var response = await _httpClient.SendAsync(httpRequest).ConfigureAwait(false))
            {
                var content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return new ElasticResponse(response.StatusCode, content);
            }
        }

        private bool TryEnterRequest()
        {
            lock (_lifecycleLock)
            {
                if (_disposed)
                {
                    return false;
                }

                if (_inFlight == 0)
                {
                    _drained.Reset();
                }

                _inFlight++;
                return true;
            }
        }

        private void ExitRequest()
        {
            lock (_lifecycleLock)
            {
                _inFlight--;
                if (_inFlight == 0)
                {
                    _drained.Set();
                    if (_disposeWaitFinished)
                    {
                        _drained.Dispose();
                    }
                }
            }
        }

        private void ExecuteRequest(Func<ElasticRequest> createRequest)
        {
            if (!TryEnterRequest())
            {
                ReportRequestError(new ObjectDisposedException(nameof(WebElasticClient)));
                return;
            }

            try
            {
                ElasticRequest request;
                try
                {
                    request = createRequest();
                }
                catch (Exception ex)
                {
                    ReportRequestError(ex);
                    return;
                }

                ElasticResponse response;
                try
                {
                    response = Send(request);
                }
                catch (Exception ex)
                {
                    ReportRequestError(ex);
                    return;
                }

                try
                {
                    _responseValidator.ValidateResponse(response);
                }
                catch (Exception ex)
                {
                    _eventWriter.Error(GetType(), "Got error while reading response from ElasticSearch", ex);
                }
            }
            finally
            {
                ExitRequest();
            }
        }

        private async Task ExecuteRequestAsync(Func<ElasticRequest> createRequest)
        {
            if (!TryEnterRequest())
            {
                ReportRequestError(new ObjectDisposedException(nameof(WebElasticClient)));
                return;
            }

            try
            {
                ElasticRequest request;
                try
                {
                    request = createRequest();
                }
                catch (Exception ex)
                {
                    ReportRequestError(ex);
                    return;
                }

                ElasticResponse response;
                try
                {
                    response = await SendAsync(request).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ReportRequestError(ex);
                    return;
                }

                try
                {
                    _responseValidator.ValidateResponse(response);
                }
                catch (Exception ex)
                {
                    _eventWriter.Error(GetType(), "Got error while reading response from ElasticSearch", ex);
                }
            }
            finally
            {
                ExitRequest();
            }
        }

        private void ReportRequestError(Exception ex)
        {
            _eventWriter.Error(GetType(), "Invalid request to ElasticSearch", ex);
        }

        public override void Dispose()
        {
            lock (_lifecycleLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            _drained.Wait(5000);
            _httpClient.Dispose();

            lock (_lifecycleLock)
            {
                _disposeWaitFinished = true;
                if (_inFlight == 0)
                {
                    _drained.Dispose();
                }
            }
        }
    }
}
