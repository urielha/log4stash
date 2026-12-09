using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using log4net;
using log4net.Config;
using log4net.Util;
using log4stash.Authentication;
using log4stash.Authentication.Aws;
using log4stash.Configuration;
using log4stash.ElasticClient;
using log4stash.ErrorHandling;
using NSubstitute;
using NUnit.Framework;

namespace log4stash.UnitTests
{
    [TestFixture]
    public class AuthenticationTests
    {
        private static string GetHeaderValue(HttpRequestMessage request, string headerName)
        {
            if (request.Headers.TryGetValues(headerName, out var values))
            {
                return string.Join(",", values);
            }

            return null;
        }

        private class TestableAws4Signer : Aws4SignerBase
        {
            public string ExposeCanonicalizeHeaders(IDictionary<string, string> headers)
            {
                return CanonicalizeHeaders(headers);
            }

            public string ExposeCanonicalResourcePath(Uri endpointUri)
            {
                return CanonicalResourcePath(endpointUri);
            }
        }

        [Test]
        public void BasicAuthenticationMethod_Authenticate_SetsUtf8Base64AuthorizationHeader()
        {
            var method = new BasicAuthenticationMethod
            {
                Username = "elastic",
                Password = "secret"
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");
            var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("elastic:secret"));

            method.Authenticate(request, string.Empty);

            request.Headers.Authorization.Should().NotBeNull();
            request.Headers.Authorization.ToString().Should().Be(expected);
        }

        [Test]
        public void BasicAuthenticationMethod_Authenticate_EncodesNonAsciiCredentialsAsUtf8()
        {
            var method = new BasicAuthenticationMethod
            {
                Username = "us\u00e9r",
                Password = "p\u00e4ss:w\u00f6rd"
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");
            var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("us\u00e9r:p\u00e4ss:w\u00f6rd"));

            method.Authenticate(request, string.Empty);

            request.Headers.Authorization.Should().NotBeNull();
            request.Headers.Authorization.ToString().Should().Be(expected);
        }

        [Test]
        public void ApiKeyAuthenticationMethod_UsesApiKeyBase64_WhenProvided()
        {
            var method = new ApiKeyAuthenticationMethod
            {
                ApiKeyBase64 = "cHJlLWVuY29kZWQta2V5",
                Id = "ignored-id",
                ApiKey = "ignored-key"
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");

            method.Authenticate(request, string.Empty);

            request.Headers.Authorization.Should().NotBeNull();
            request.Headers.Authorization.ToString().Should().Be("ApiKey cHJlLWVuY29kZWQta2V5");
        }

        [Test]
        public void ApiKeyAuthenticationMethod_TrimsWhitespaceFromApiKeyBase64()
        {
            var method = new ApiKeyAuthenticationMethod
            {
                ApiKeyBase64 = "  cHJlLWVuY29kZWQta2V5 \r\n"
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");

            method.Authenticate(request, string.Empty);

            request.Headers.Authorization.Should().NotBeNull();
            request.Headers.Authorization.ToString().Should().Be("ApiKey cHJlLWVuY29kZWQta2V5");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void ApiKeyAuthenticationMethod_EncodesIdAndApiKeyAsUtf8Base64_WhenApiKeyBase64IsNullOrWhitespace(string apiKeyBase64)
        {
            var method = new ApiKeyAuthenticationMethod
            {
                ApiKeyBase64 = apiKeyBase64,
                Id = "my-id",
                ApiKey = "my-k\u00e9y"
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");
            var expected = "ApiKey " + Convert.ToBase64String(Encoding.UTF8.GetBytes("my-id:my-k\u00e9y"));

            method.Authenticate(request, string.Empty);

            request.Headers.Authorization.Should().NotBeNull();
            request.Headers.Authorization.ToString().Should().Be(expected);
        }

        [Test]
        public void AuthenticationMethodChooser_NoMethodAdded_IsNoOp()
        {
            var eventWriter = Substitute.For<IExternalEventWriter>();
            var chooser = new AuthenticationMethodChooser(eventWriter);
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");

            chooser.Authenticate(request, string.Empty);

            request.Headers.Should().BeEmpty();
        }

        [Test]
        public void AuthenticationMethodChooser_AddBasic_DelegatesToBasicMethod()
        {
            var chooser = new AuthenticationMethodChooser(Substitute.For<IExternalEventWriter>());
            chooser.AddBasic(new BasicAuthenticationMethod { Username = "u", Password = "p" });
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");

            chooser.Authenticate(request, string.Empty);

            request.Headers.Authorization.ToString().Should().Be(
                "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("u:p")));
        }

        [Test]
        public void AuthenticationMethodChooser_AddApiKey_DelegatesToApiKeyMethod()
        {
            IAuthenticationMethodChooser chooser = new AuthenticationMethodChooser(Substitute.For<IExternalEventWriter>());
            chooser.AddApiKey(new ApiKeyAuthenticationMethod { ApiKeyBase64 = "YWJj" });
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");

            chooser.Authenticate(request, string.Empty);

            request.Headers.Authorization.ToString().Should().Be("ApiKey YWJj");
        }

        [Test]
        public void AuthenticationMethodChooser_AddAws_SetsEventWriterAndDelegates()
        {
            var eventWriter = Substitute.For<IExternalEventWriter>();
            var chooser = new AuthenticationMethodChooser(eventWriter);
            chooser.AddAws(new AwsAuthenticationMethod
            {
                Aws4SignerAccessKey = "AKIAIOSFODNN7EXAMPLE",
                Aws4SignerSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
                Aws4SignerRegion = "us-east-1"
            });

            using var request = new HttpRequestMessage(HttpMethod.Post, "https://search-domain.us-east-1.es.amazonaws.com/_bulk");

            chooser.Authenticate(request, "{}\n");

            GetHeaderValue(request, "Authorization").Should().StartWith("AWS4-HMAC-SHA256 ");
            eventWriter.Received().Debug(typeof(Aws4SignerForAuthorizationHeader), Arg.Is<string>(s => s.Contains("CanonicalRequest:")));
        }

        [Test]
        public void AuthenticationMethodChooser_AddFilter_DelegatesToCustomAuthenticator()
        {
            var chooser = new AuthenticationMethodChooser(Substitute.For<IExternalEventWriter>());
            var custom = Substitute.For<IAuthenticationMethod>();
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://es.example.com/_bulk");

            chooser.AddFilter(custom);
            chooser.Authenticate(request, "payload");

            custom.Received(1).Authenticate(request, "payload");
        }

        [Test]
        public void AwsAuthenticationMethod_Authenticate_SetsExpectedHeadersAndSignatureFormat()
        {
            var eventWriter = Substitute.For<IExternalEventWriter>();
            var method = new AwsAuthenticationMethod
            {
                Aws4SignerAccessKey = "AKIAIOSFODNN7EXAMPLE",
                Aws4SignerSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
                Aws4SignerRegion = "eu-west-1",
                EventWriter = eventWriter
            };
            const string body = "{\"index\":{\"_index\":\"logs\"}}\n{\"msg\":\"hello\"}\n";
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://search-test.eu-west-1.es.amazonaws.com/_bulk");

            var expectedBodyHash = Aws4SignerBase.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(body)),
                true);

            method.Authenticate(request, body);

            GetHeaderValue(request, Aws4SignerBase.X_Amz_Content_SHA256).Should().Be(expectedBodyHash);
            GetHeaderValue(request, "content-type").Should().BeNull();
            GetHeaderValue(request, Aws4SignerBase.X_Amz_Date).Should().MatchRegex(@"^\d{8}T\d{6}Z$");
            GetHeaderValue(request, "host").Should().BeNull();

            var authHeader = GetHeaderValue(request, "Authorization");
            authHeader.Should().MatchRegex(
                @"^AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/\d{8}/eu-west-1/es/aws4_request, " +
                @"SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date, " +
                @"Signature=[0-9a-f]{64}$");
        }

        [Test]
        public void AwsAuthenticationMethod_Authenticate_GuardsNullBody()
        {
            var method = new AwsAuthenticationMethod
            {
                Aws4SignerAccessKey = "AKIAIOSFODNN7EXAMPLE",
                Aws4SignerSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
                Aws4SignerRegion = "us-east-1",
                EventWriter = Substitute.For<IExternalEventWriter>()
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://search-test.us-east-1.es.amazonaws.com/_bulk");

            Action act = () => method.Authenticate(request, null);

            act.Should().NotThrow();
            GetHeaderValue(request, Aws4SignerBase.X_Amz_Content_SHA256)
                .Should().Be("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
            GetHeaderValue(request, "Authorization").Should().StartWith("AWS4-HMAC-SHA256 ");
        }

        [Test]
        public void AwsAuthenticationMethod_Authenticate_SucceedsWhenEventWriterIsNull()
        {
            var method = new AwsAuthenticationMethod
            {
                Aws4SignerAccessKey = "AKIAIOSFODNN7EXAMPLE",
                Aws4SignerSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
                Aws4SignerRegion = "us-east-1"
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://search-test.us-east-1.es.amazonaws.com/_bulk");

            Action act = () => method.Authenticate(request, "{}\n");

            act.Should().NotThrow();
            GetHeaderValue(request, Aws4SignerBase.X_Amz_Date).Should().MatchRegex(@"^\d{8}T\d{6}Z$");
            GetHeaderValue(request, "Authorization").Should().StartWith("AWS4-HMAC-SHA256 ");
        }

        [Test]
        public void Aws4SignerForAuthorizationHeader_ComputeSignature_MatchesKnownAnswerVector()
        {
            const string body = "{\"index\":{\"_index\":\"logs\"}}\n{\"msg\":\"hello\"}\n";
            var bodyHash = Aws4SignerBase.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)), true);
            var headers = new Dictionary<string, string>
            {
                { Aws4SignerBase.X_Amz_Content_SHA256, bodyHash },
                { "content-type", WebElasticClient.JsonContentType }
            };
            var signer = new Aws4SignerForAuthorizationHeader(Substitute.For<IExternalEventWriter>())
            {
                EndpointUri = new Uri("https://search-test.us-east-1.es.amazonaws.com/_bulk"),
                HttpMethod = "POST",
                Service = "es",
                Region = "us-east-1"
            };
            var fixedUtcTime = new DateTime(2026, 1, 15, 12, 30, 0, DateTimeKind.Utc);

            var authorization = signer.ComputeSignature(
                headers,
                "",
                bodyHash,
                "AKIAIOSFODNN7EXAMPLE",
                "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
                fixedUtcTime);

            authorization.Should().Be(
                "AWS4-HMAC-SHA256 " +
                "Credential=AKIAIOSFODNN7EXAMPLE/20260115/us-east-1/es/aws4_request, " +
                "SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date, " +
                "Signature=c20b997b49840b8ab7da2411c858b013b1ea10154de1704d48a46defba8818ba");
        }

        [Test]
        public void WebElasticClient_WithAwsAuth_SendsSignedRequestWithNormalizedPathAndCharsetFreeContentType()
        {
            var eventWriter = Substitute.For<IExternalEventWriter>();
            var awsAuth = new AwsAuthenticationMethod
            {
                Aws4SignerAccessKey = "AKIAIOSFODNN7EXAMPLE",
                Aws4SignerSecretKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
                Aws4SignerRegion = "eu-west-1",
                EventWriter = eventWriter
            };
            var servers = new ServerDataCollection
            {
                new ServerData { Address = "search-test.eu-west-1.es.amazonaws.com", Port = 443, Path = "/es5/" }
            };
            using var handler = new StubHttpMessageHandler();
            using var client = new WebElasticClient(
                servers, 10000, ssl: true, allowSelfSignedServerCert: false, awsAuth,
                handler, new RequestFactory(), new ResponseValidator(), eventWriter);

            var bulk = new[]
            {
                new InnerBulkOperation
                {
                    IndexName = "logs-2026",
                    IndexType = null,
                    IndexOperationParams = new Dictionary<string, string>(),
                    Document = new Dictionary<string, object> { { "msg", "hello" } }
                }
            };

            client.IndexBulk(bulk);

            handler.SendCount.Should().Be(1);
            handler.LastRequest.RequestUri.Should().Be(new Uri("https://search-test.eu-west-1.es.amazonaws.com:443/es5/_bulk"));
            handler.LastContentTypeHeader.Should().Be("application/json");
            GetHeaderValue(handler.LastRequest, Aws4SignerBase.X_Amz_Date).Should().MatchRegex(@"^\d{8}T\d{6}Z$");
            var expectedBodyHash = Aws4SignerBase.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(handler.LastRequestBody)), true);
            GetHeaderValue(handler.LastRequest, Aws4SignerBase.X_Amz_Content_SHA256).Should().Be(expectedBodyHash);
            GetHeaderValue(handler.LastRequest, "Authorization").Should().Contain("SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date");
        }

        [Test]
        public void Aws4SignerForAuthorizationHeader_ComputeSignature_SortsQueryParamsAndUsesNonDefaultPort()
        {
            var debugMessages = new List<string>();
            var eventWriter = Substitute.For<IExternalEventWriter>();
            eventWriter.When(w => w.Debug(Arg.Any<Type>(), Arg.Any<string>()))
                .Do(ci => debugMessages.Add(ci.Arg<string>()));

            var signer = new Aws4SignerForAuthorizationHeader(eventWriter)
            {
                EndpointUri = new Uri("https://es.example.com:9200/_bulk"),
                HttpMethod = "POST",
                Service = "es",
                Region = "us-west-2"
            };
            var headers = new Dictionary<string, string>
            {
                { "X-Custom-Header", "  hello   world\t\tfoo  " }
            };

            var authorization = signer.ComputeSignature(
                headers,
                "z=last&a=first&flag",
                "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                "TESTACCESS",
                "TESTSECRET");

            headers["Host"].Should().Be("es.example.com:9200");
            authorization.Should().Contain("SignedHeaders=host;x-amz-date;x-custom-header");

            var canonicalRequestLog = debugMessages.First(m => m.Contains("CanonicalRequest:"));
            canonicalRequestLog.Should().Contain("a=first&flag=&z=last\n");
            canonicalRequestLog.Should().Contain("host:es.example.com:9200\n");
            canonicalRequestLog.Should().Contain("x-custom-header:hello world foo\n");
        }

        [Test]
        public void Aws4SignerForAuthorizationHeader_ComputeSignature_OmitsDefaultPortFromHostHeader()
        {
            var eventWriter = Substitute.For<IExternalEventWriter>();
            var signer = new Aws4SignerForAuthorizationHeader(eventWriter)
            {
                EndpointUri = new Uri("https://es.example.com/_bulk"),
                HttpMethod = "POST",
                Service = "es",
                Region = "us-east-1"
            };
            var headers = new Dictionary<string, string>();

            signer.ComputeSignature(
                headers,
                string.Empty,
                "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                "TESTACCESS",
                "TESTSECRET");

            headers["Host"].Should().Be("es.example.com");
            headers.Should().ContainKey(Aws4SignerBase.X_Amz_Date);
        }

        [Test]
        public void Aws4SignerBase_CanonicalResourcePath_UrlEncodesSpecialCharactersAndPreservesPathChars()
        {
            var signer = new TestableAws4Signer();

            var encoded = signer.ExposeCanonicalResourcePath(new Uri("https://es.example.com/logs+2026/a@b~c_d-e.f:1"));

            encoded.Should().Be("/logs%2B2026/a%40b~c_d-e.f:1");
        }

        [Test]
        public void Aws4SignerBase_CanonicalizeHeaders_ReturnsEmptyForNullOrEmptyDictionary()
        {
            var signer = new TestableAws4Signer();

            signer.ExposeCanonicalizeHeaders(null).Should().BeEmpty();
            signer.ExposeCanonicalizeHeaders(new Dictionary<string, string>()).Should().BeEmpty();
        }

        [Test]
        public void XmlConfigurator_WithBasicAuthenticationMethod_ConfiguresAppenderWithoutErrors()
        {
            const string xml = @"
<log4net>
  <appender name=""ElasticSearchAppender"" type=""log4stash.ElasticSearchAppender, log4stash"">
    <Server>localhost</Server>
    <Port>9200</Port>
    <BulkIdleTimeout>-1</BulkIdleTimeout>
    <AuthenticationMethod>
      <Basic>
        <Username>elastic</Username>
        <Password>secret</Password>
      </Basic>
    </AuthenticationMethod>
  </appender>
  <root>
    <level value=""ALL"" />
    <appender-ref ref=""ElasticSearchAppender"" />
  </root>
</log4net>";

            var repoName = "XmlConfigBasicAuth_" + Guid.NewGuid().ToString("N");
            var repo = LogManager.CreateRepository(repoName);
            try
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                var messages = XmlConfigurator.Configure(repo, stream).Cast<LogLog>().ToList();

                messages.Where(m => m.Prefix.Contains("ERROR", StringComparison.OrdinalIgnoreCase)).Should().BeEmpty();

                var appender = repo.GetAppenders().OfType<ElasticSearchAppender>().Single();
                using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:9200/_bulk");
                appender.AuthenticationMethod.Authenticate(request, string.Empty);

                var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("elastic:secret"));
                request.Headers.Authorization.Should().NotBeNull();
                request.Headers.Authorization.ToString().Should().Be(expected);
            }
            finally
            {
                LogManager.ShutdownRepository(repoName);
            }
        }

        [Test]
        public void XmlConfigurator_WithApiKeyAuthenticationMethod_ConfiguresAppenderWithoutErrors()
        {
            const string xml = @"
<log4net>
  <appender name=""ElasticSearchAppender"" type=""log4stash.ElasticSearchAppender, log4stash"">
    <Server>localhost</Server>
    <Port>9200</Port>
    <BulkIdleTimeout>-1</BulkIdleTimeout>
    <AuthenticationMethod>
      <ApiKey>
        <ApiKeyBase64>aWQ6YXBpa2V5</ApiKeyBase64>
      </ApiKey>
    </AuthenticationMethod>
  </appender>
  <root>
    <level value=""ALL"" />
    <appender-ref ref=""ElasticSearchAppender"" />
  </root>
</log4net>";

            var repoName = "XmlConfigApiKeyAuth_" + Guid.NewGuid().ToString("N");
            var repo = LogManager.CreateRepository(repoName);
            try
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                var messages = XmlConfigurator.Configure(repo, stream).Cast<LogLog>().ToList();

                messages.Where(m => m.Prefix.Contains("ERROR", StringComparison.OrdinalIgnoreCase)).Should().BeEmpty();

                var appender = repo.GetAppenders().OfType<ElasticSearchAppender>().Single();
                using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:9200/_bulk");
                appender.AuthenticationMethod.Authenticate(request, string.Empty);

                request.Headers.Authorization.Should().NotBeNull();
                request.Headers.Authorization.ToString().Should().Be("ApiKey aWQ6YXBpa2V5");
            }
            finally
            {
                LogManager.ShutdownRepository(repoName);
            }
        }

        [Test]
        public void XmlConfigurator_WithAwsAuthenticationMethod_ConfiguresAppenderWithoutErrors()
        {
            const string xml = @"
<log4net>
  <appender name=""ElasticSearchAppender"" type=""log4stash.ElasticSearchAppender, log4stash"">
    <Server>search-test.us-east-1.es.amazonaws.com</Server>
    <Port>443</Port>
    <Ssl>true</Ssl>
    <BulkIdleTimeout>-1</BulkIdleTimeout>
    <AuthenticationMethod>
      <Aws>
        <Aws4SignerAccessKey>AKIAIOSFODNN7EXAMPLE</Aws4SignerAccessKey>
        <Aws4SignerSecretKey>wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY</Aws4SignerSecretKey>
        <Aws4SignerRegion>us-east-1</Aws4SignerRegion>
      </Aws>
    </AuthenticationMethod>
  </appender>
  <root>
    <level value=""ALL"" />
    <appender-ref ref=""ElasticSearchAppender"" />
  </root>
</log4net>";

            var repoName = "XmlConfigAwsAuth_" + Guid.NewGuid().ToString("N");
            var repo = LogManager.CreateRepository(repoName);
            try
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
                var messages = XmlConfigurator.Configure(repo, stream).Cast<LogLog>().ToList();

                messages.Where(m => m.Prefix.Contains("ERROR", StringComparison.OrdinalIgnoreCase)).Should().BeEmpty();

                var appender = repo.GetAppenders().OfType<ElasticSearchAppender>().Single();
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://search-test.us-east-1.es.amazonaws.com/_bulk");
                appender.AuthenticationMethod.Authenticate(request, "{}\n");

                GetHeaderValue(request, "Authorization").Should().StartWith("AWS4-HMAC-SHA256 ");
            }
            finally
            {
                LogManager.ShutdownRepository(repoName);
            }
        }
    }
}
