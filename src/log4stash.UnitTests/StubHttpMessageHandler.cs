using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace log4stash.UnitTests
{
    internal sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _sendAsync;
        private readonly Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> _send;

        public HttpRequestMessage LastRequest { get; private set; }
        public string LastRequestBody { get; private set; }
        public string LastContentTypeHeader { get; private set; }
        public int SendCount { get; private set; }
        public bool IsDisposed { get; private set; }

        public StubHttpMessageHandler(HttpStatusCode statusCode = HttpStatusCode.OK, string responseContent = "{\"took\":1,\"errors\":false,\"items\":[]}")
            : this((req, ct) => Task.FromResult(CreateResponse(statusCode, responseContent)))
        {
        }

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
        {
            _sendAsync = sendAsync ?? throw new ArgumentNullException(nameof(sendAsync));
        }

        public StubHttpMessageHandler(
            Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send,
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
        {
            _send = send;
            _sendAsync = sendAsync ?? throw new ArgumentNullException(nameof(sendAsync));
        }

        public static HttpResponseMessage CreateResponse(HttpStatusCode statusCode, string content = "")
        {
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content ?? string.Empty, Encoding.UTF8, "application/json")
            };
        }

        private void Capture(HttpRequestMessage request)
        {
            SendCount++;
            LastRequest = request;
            LastContentTypeHeader = request.Content?.Headers?.ContentType?.ToString();
            LastRequestBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
        }

#if NET
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Capture(request);
            if (_send != null)
            {
                return _send(request, cancellationToken);
            }

            return _sendAsync(request, cancellationToken).GetAwaiter().GetResult();
        }
#endif

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Capture(request);
            return _sendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                IsDisposed = true;
            }

            base.Dispose(disposing);
        }
    }
}
