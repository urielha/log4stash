using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using log4stash.Authentication;
using log4stash.Configuration;
using log4stash.ElasticClient;
using log4stash.ErrorHandling;
using NSubstitute;
using NUnit.Framework;

namespace log4stash.UnitTests
{
    [TestFixture]
    class WebElasticClientTests
    {
        private IAuthenticationMethod _authenticator;
        private IRequestFactory _requestFactory;
        private IResponseValidator _responseValidator;
        private IExternalEventWriter _eventWriter;

        private static readonly IServerDataCollection OneServer = new ServerDataCollection
            { new ServerData { Address = "address", Path = "", Port = 9200 } };

        private static readonly IServerDataCollection MultiServers = new ServerDataCollection
        {
            new ServerData { Address = "address1", Path = "", Port = 9201 },
            new ServerData { Address = "address2", Path = "", Port = 9202 },
            new ServerData { Address = "address3", Path = "", Port = 9203 }
        };

        private static readonly TestCaseData[] ServerTestCases =
        {
            new TestCaseData(OneServer),
            new TestCaseData(MultiServers),
        };

        private static ElasticRequest DefaultBulkRequest() =>
            new ElasticRequest(HttpMethod.Post, "_bulk", "{}\n");

        private static ElasticRequest DefaultTemplateRequest() =>
            new ElasticRequest(HttpMethod.Put, "_template/template", "body");

        [SetUp]
        public void Setup()
        {
            _authenticator = Substitute.For<IAuthenticationMethod>();
            _requestFactory = Substitute.For<IRequestFactory>();
            _requestFactory.PrepareRequest(Arg.Any<IEnumerable<InnerBulkOperation>>()).Returns(DefaultBulkRequest());
            _requestFactory.CreatePutTemplateRequest(Arg.Any<string>(), Arg.Any<string>()).Returns(DefaultTemplateRequest());
            _eventWriter = Substitute.For<IExternalEventWriter>();
            _responseValidator = Substitute.For<IResponseValidator>();
        }

        [Test]
        [TestCaseSource(nameof(ServerTestCases))]
        public void SHOULD_SEND_REQUEST_TO_SERVER_IN_COLLECTION(IServerDataCollection servers)
        {
            const int timeout = 0;
            var handler = new StubHttpMessageHandler();
            using var client = new WebElasticClient(servers, timeout, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            client.IndexBulk(null);

            handler.SendCount.Should().Be(1);
            handler.LastRequest.RequestUri.AbsolutePath.Should().Be("/_bulk");
            handler.LastRequest.Method.Should().Be(HttpMethod.Post);
            _authenticator.Received(1).Authenticate(handler.LastRequest, "{}\n");
        }

        [TestCase("", "http://address:9200/")]
        [TestCase("/", "http://address:9200/")]
        [TestCase("es5", "http://address:9200/es5/")]
        [TestCase("/es5", "http://address:9200/es5/")]
        [TestCase("/es5/", "http://address:9200/es5/")]
        public void SERVER_DATA_PATH_IS_NORMALIZED(string path, string expectedUrl)
        {
            var servers = new ServerDataCollection
            {
                new ServerData { Address = "address", Port = 9200, Path = path }
            };
            using var client = new WebElasticClient(servers, 10000, false, false, _authenticator,
                new StubHttpMessageHandler(), _requestFactory, _responseValidator, _eventWriter);

            client.Url.Should().Be(expectedUrl);
        }

        [TestCase(5000, 5000)]
        [TestCase(0, 100000)]
        [TestCase(-1, -1)]
        [TestCase(-5, 100000)]
        public void TIMEOUT_IS_MAPPED_TO_HTTP_CLIENT_TIMEOUT(int configuredTimeoutMs, int expectedTimeoutMs)
        {
            var expected = expectedTimeoutMs == Timeout.Infinite
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromMilliseconds(expectedTimeoutMs);

            using var client = new WebElasticClient(OneServer, configuredTimeoutMs, false, false, _authenticator,
                new StubHttpMessageHandler(), _requestFactory, _responseValidator, _eventWriter);

            client.HttpTimeout.Should().Be(expected);
        }

        [Test]
        public void EXCEPTION_IN_HTTP_HANDLER_SHOULD_NOT_THROW_IN_CLIENT()
        {
            var handler = new StubHttpMessageHandler((req, ct) => throw new HttpRequestException("network error"));
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            Action act = () => client.IndexBulk(null);

            act.Should().NotThrow();
        }

        [Test]
        public async Task EXCEPTION_IN_HTTP_HANDLER_ASYNC_SHOULD_NOT_THROW_IN_CLIENT()
        {
            var handler = new StubHttpMessageHandler((req, ct) => throw new HttpRequestException("network error"));
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            Func<Task> act = () => client.IndexBulkAsync(null);

            await act.Should().NotThrowAsync();
        }

        [Test]
        public void EXCEPTION_IN_HTTP_HANDLER_SHOULD_WRITE_ERROR_TO_EVENT_WRITER()
        {
            var exception = new HttpRequestException("network error");
            var handler = new StubHttpMessageHandler((req, ct) => throw exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            client.IndexBulk(null);

            _eventWriter.Received().Error(Arg.Any<Type>(), Arg.Any<string>(), exception);
        }

        [Test]
        public async Task EXCEPTION_IN_HTTP_HANDLER_ASYNC_SHOULD_WRITE_ERROR_TO_EVENT_WRITER()
        {
            var exception = new HttpRequestException("network error");
            var handler = new StubHttpMessageHandler((req, ct) => throw exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            await client.IndexBulkAsync(null);

            _eventWriter.Received().Error(Arg.Any<Type>(), Arg.Any<string>(), exception);
        }

        [Test]
        public async Task PREPARE_REQUEST_EXCEPTION_IN_INDEX_BULK_ASYNC_DOES_NOT_THROW_AND_LOGS_ERROR()
        {
            var exception = new InvalidOperationException("serialization failure");
            _requestFactory.WhenForAnyArgs(x => x.PrepareRequest(null)).Throw(exception);
            var handler = new StubHttpMessageHandler();
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            Func<Task> act = () => client.IndexBulkAsync(null);

            await act.Should().NotThrowAsync();
            handler.SendCount.Should().Be(0);
            _eventWriter.Received(1).Error(typeof(WebElasticClient), "Invalid request to ElasticSearch", exception);
        }

        [Test]
        public void PREPARE_REQUEST_EXCEPTION_IN_INDEX_BULK_DOES_NOT_THROW_AND_LOGS_ERROR()
        {
            var exception = new InvalidOperationException("serialization failure");
            _requestFactory.WhenForAnyArgs(x => x.PrepareRequest(null)).Throw(exception);
            var handler = new StubHttpMessageHandler();
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            Action act = () => client.IndexBulk(null);

            act.Should().NotThrow();
            handler.SendCount.Should().Be(0);
            _eventWriter.Received(1).Error(typeof(WebElasticClient), "Invalid request to ElasticSearch", exception);
        }

        [Test]
        public void INVALID_INDEX_RESPONSE_SHOULD_NOT_THROW_EXCEPTION_WHEN_NOT_ASYNC()
        {
            var exception = new Exception();
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            client.IndexBulk(null);

            _eventWriter.ReceivedWithAnyArgs().Error(null, null, null);
        }

        [Test]
        public async Task INVALID_INDEX_RESPONSE_SHOULD_NOT_THROW_EXCEPTION_WHEN_ASYNC()
        {
            var exception = new Exception();
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            await client.IndexBulkAsync(null);
        }

        [Test]
        public void INVALID_INDEX_RESPONSE_SHOULD_WRITE_ERROR_TO_EVENT_WRITER_WHEN_NOT_ASYNC()
        {
            var exception = new Exception();
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            client.IndexBulk(null);

            _eventWriter.Received().Error(Arg.Any<Type>(), Arg.Any<string>(), exception);
        }

        [Test]
        public async Task INVALID_INDEX_RESPONSE_SHOULD_WRITE_ERROR_TO_EVENT_WRITER_WHEN_ASYNC()
        {
            var exception = new Exception();
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            await client.IndexBulkAsync(null);

            _eventWriter.Received().Error(Arg.Any<Type>(), Arg.Any<string>(), exception);
        }

        [Test]
        public void INVALID_PUT_TEMPLATE_RESPONSE_SHOULD_NOT_THROW_EXCEPTION_WHEN_NOT_ASYNC()
        {
            var exception = new Exception();
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            client.PutTemplateRaw("template", "body");
        }

        [Test]
        public async Task INVALID_PUT_TEMPLATE_RESPONSE_SHOULD_NOT_THROW_EXCEPTION_WHEN_ASYNC()
        {
            var exception = new Exception();
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            await client.PutTemplateRawAsync("template", "body");
        }

        [Test]
        public void INVALID_PUT_TEMPLATE_RESPONSE_SHOULD_WRITE_ERROR_TO_EVENT_WRITER_WHEN_NOT_ASYNC()
        {
            var exception = new Exception();
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            client.PutTemplateRaw("template", "body");

            _eventWriter.Received().Error(Arg.Any<Type>(), Arg.Any<string>(), exception);
        }

        [Test]
        public async Task INVALID_PUT_TEMPLATE_RESPONSE_SHOULD_WRITE_ERROR_TO_EVENT_WRITER_WHEN_ASYNC()
        {
            var exception = new Exception();
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            await client.PutTemplateRawAsync("template", "body");

            _eventWriter.Received().Error(Arg.Any<Type>(), Arg.Any<string>(), exception);
        }

        [Test]
        public async Task VALID_PUT_TEMPLATE_RESPONSE_SHOULD_NOT_WRITE_ERROR_TO_EVENT_WRITER_WHEN_ASYNC()
        {
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            await client.PutTemplateRawAsync("template", "body");

            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null, null);
        }

        [Test]
        public void VALID_PUT_TEMPLATE_RESPONSE_SHOULD_NOT_WRITE_ERROR_TO_EVENT_WRITER_WHEN_NOT_ASYNC()
        {
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            client.PutTemplateRaw("template", "body");

            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null, null);
        }

        [Test]
        public void VALID_INDEX_RESPONSE_SHOULD_NOT_WRITE_ERROR_TO_EVENT_WRITER_WHEN_NOT_ASYNC()
        {
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            client.IndexBulk(null);

            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null, null);
        }

        [Test]
        public async Task VALID_INDEX_RESPONSE_SHOULD_NOT_WRITE_ERROR_TO_EVENT_WRITER_WHEN_ASYNC()
        {
            using var client = new WebElasticClient(OneServer, 0, false, false, _authenticator, new StubHttpMessageHandler(),
                _requestFactory, _responseValidator, _eventWriter);

            await client.IndexBulkAsync(null);

            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null, null);
        }

        [Test]
        public void PUT_INDEX_TEMPLATE_RAW_FORWARDS_TO_REQUEST_FACTORY()
        {
            var handler = new StubHttpMessageHandler();
            var request = new ElasticRequest(HttpMethod.Put, "_index_template/tpl", "body");
            _requestFactory.CreatePutIndexTemplateRequest("tpl", "body").Returns(request);
            using var client = new WebElasticClient(OneServer, 1000, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            client.PutIndexTemplateRaw("tpl", "body");

            _requestFactory.Received(1).CreatePutIndexTemplateRequest("tpl", "body");
            _requestFactory.DidNotReceiveWithAnyArgs().CreatePutTemplateRequest(null, null);
            handler.SendCount.Should().Be(1);
            handler.LastRequest.RequestUri.AbsolutePath.Should().Be("/_index_template/tpl");
            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null);
            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null, null);
        }

        [Test]
        public async Task PUT_INDEX_TEMPLATE_RAW_ASYNC_VALID_RESPONSE_DOES_NOT_LOG_ERROR()
        {
            var handler = new StubHttpMessageHandler();
            var request = new ElasticRequest(HttpMethod.Put, "_index_template/tpl", "body");
            _requestFactory.CreatePutIndexTemplateRequest("tpl", "body").Returns(request);
            using var client = new WebElasticClient(OneServer, 1000, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            await client.PutIndexTemplateRawAsync("tpl", "body");

            _requestFactory.Received(1).CreatePutIndexTemplateRequest("tpl", "body");
            _requestFactory.DidNotReceiveWithAnyArgs().CreatePutTemplateRequest(null, null);
            handler.SendCount.Should().Be(1);
            handler.LastRequest.RequestUri.AbsolutePath.Should().Be("/_index_template/tpl");
            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null);
            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null, null);
        }

        [Test]
        public async Task PUT_INDEX_TEMPLATE_RAW_ASYNC_INVALID_RESPONSE_LOGS_ERROR_AND_DOES_NOT_THROW()
        {
            var request = new ElasticRequest(HttpMethod.Put, "_index_template/tpl", "body");
            _requestFactory.CreatePutIndexTemplateRequest("tpl", "body").Returns(request);
            var exception = new Exception("validation error");
            _responseValidator.WhenForAnyArgs(x => x.ValidateResponse(null)).Throw(exception);
            using var client = new WebElasticClient(OneServer, 1000, false, false, _authenticator,
                new StubHttpMessageHandler(), _requestFactory, _responseValidator, _eventWriter);

            Func<Task> act = () => client.PutIndexTemplateRawAsync("tpl", "body");

            await act.Should().NotThrowAsync();
            _eventWriter.Received(1).Error(Arg.Any<Type>(), Arg.Any<string>(), exception);
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        public void DISPOSE_DOES_NOT_THROW_AND_IS_IDEMPOTENT(bool ssl, bool allowSelfSigned)
        {
            var client = new WebElasticClient(OneServer, 1000, ssl, allowSelfSigned, _authenticator,
                new StubHttpMessageHandler(), _requestFactory, _responseValidator, _eventWriter);

            Action act = () =>
            {
                client.Dispose();
                client.Dispose();
            };

            act.Should().NotThrow();
        }

        [Test]
        public async Task DISPOSE_WAITS_FOR_IN_FLIGHT_ASYNC_REQUEST_BEFORE_DISPOSING_HTTP_CLIENT()
        {
            var handlerEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseResponse = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

            var handler = new StubHttpMessageHandler(async (req, ct) =>
            {
                handlerEntered.TrySetResult(true);
                return await releaseResponse.Task.WaitAsync(ct).ConfigureAwait(false);
            });

            var client = new WebElasticClient(OneServer, 10000, false, false, _authenticator, handler,
                _requestFactory, _responseValidator, _eventWriter);

            var sendTask = client.IndexBulkAsync(null);
            await handlerEntered.Task;

            var disposeTask = Task.Run(() => client.Dispose());
            await Task.Delay(50);
            disposeTask.IsCompleted.Should().BeFalse();
            handler.IsDisposed.Should().BeFalse();

            releaseResponse.TrySetResult(StubHttpMessageHandler.CreateResponse(HttpStatusCode.OK, "{\"errors\":false}"));

            await Task.WhenAll(sendTask, disposeTask);

            handler.IsDisposed.Should().BeTrue();
            _responseValidator.Received(1).ValidateResponse(Arg.Is<ElasticResponse>(r => r.StatusCode == HttpStatusCode.OK));
            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null, null);
        }

        [Test]
        public async Task DISPOSE_WAITS_FOR_IN_FLIGHT_PREPARE_REQUEST_BEFORE_DISPOSING_HTTP_CLIENT()
        {
            var prepareEntered = new ManualResetEventSlim(false);
            var releasePrepare = new ManualResetEventSlim(false);
            var handler = new StubHttpMessageHandler();
            var requestFactory = Substitute.For<IRequestFactory>();
            requestFactory.PrepareRequest(Arg.Any<IEnumerable<InnerBulkOperation>>()).Returns(_ =>
            {
                prepareEntered.Set();
                releasePrepare.Wait(TimeSpan.FromSeconds(5));
                return DefaultBulkRequest();
            });

            var client = new WebElasticClient(OneServer, 10000, false, false, _authenticator, handler,
                requestFactory, _responseValidator, _eventWriter);

            try
            {
                var sendTask = Task.Run(() => client.IndexBulkAsync(null));
                prepareEntered.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

                var disposeTask = Task.Run(() => client.Dispose());
                await Task.Delay(50);
                disposeTask.IsCompleted.Should().BeFalse();
                handler.IsDisposed.Should().BeFalse();

                releasePrepare.Set();
                await Task.WhenAll(sendTask, disposeTask);

                handler.IsDisposed.Should().BeTrue();
                handler.SendCount.Should().Be(1);
                _responseValidator.Received(1).ValidateResponse(Arg.Is<ElasticResponse>(r => r.StatusCode == HttpStatusCode.OK));
                _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null, null);
            }
            finally
            {
                releasePrepare.Set();
                prepareEntered.Dispose();
                releasePrepare.Dispose();
            }
        }

        [Test]
        public async Task POST_DISPOSE_SEND_DOES_NOT_THROW_AND_LOGS_ERROR()
        {
            var client = new WebElasticClient(OneServer, 10000, false, false, _authenticator,
                new StubHttpMessageHandler(), _requestFactory, _responseValidator, _eventWriter);
            client.Dispose();

            Action syncAct = () => client.IndexBulk(null);
            syncAct.Should().NotThrow();
            _eventWriter.Received(1).Error(typeof(WebElasticClient), "Invalid request to ElasticSearch", Arg.Any<ObjectDisposedException>());

            Func<Task> asyncAct = () => client.IndexBulkAsync(null);
            await asyncAct.Should().NotThrowAsync();
            _eventWriter.Received(2).Error(typeof(WebElasticClient), "Invalid request to ElasticSearch", Arg.Any<ObjectDisposedException>());
        }

        [Test]
        public void VALIDATE_SELF_SIGNED_SERVER_CERT_RETURNS_TRUE_WHEN_NO_SSL_POLICY_ERRORS()
        {
            WebElasticClient.ValidateSelfSignedServerCert(null, SslPolicyErrors.None, OneServer)
                .Should().BeTrue();
        }

        [Test]
        public void VALIDATE_SELF_SIGNED_SERVER_CERT_MATCHES_SELF_SIGNED_CERT_FOR_CONFIGURED_SERVER()
        {
            using var matchingCert = CreateSelfSignedCert("address");
            using var mismatchCert = CreateSelfSignedCert("other-host");

            WebElasticClient.ValidateSelfSignedServerCert(matchingCert, SslPolicyErrors.RemoteCertificateChainErrors, OneServer)
                .Should().BeTrue();
            WebElasticClient.ValidateSelfSignedServerCert(mismatchCert, SslPolicyErrors.RemoteCertificateChainErrors, OneServer)
                .Should().BeFalse();
            WebElasticClient.ValidateSelfSignedServerCert(null, SslPolicyErrors.RemoteCertificateChainErrors, OneServer)
                .Should().BeFalse();
        }

        private static X509Certificate2 CreateSelfSignedCert(string commonName)
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest($"CN={commonName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var sanBuilder = new SubjectAlternativeNameBuilder();
            sanBuilder.AddDnsName(commonName);
            req.CertificateExtensions.Add(sanBuilder.Build());
            return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        }
    }
}
