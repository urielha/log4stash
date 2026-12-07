using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using FluentAssertions;
using log4stash.Authentication;
using log4stash.Authentication.Aws;
using log4stash.ErrorHandling;
using NSubstitute;
using NUnit.Framework;
using RestSharp;
using RestSharp.Authenticators;

namespace log4stash.UnitTests
{
    [TestFixture]
    public class AuthenticationTests
    {
        private static string GetHeaderValue(IRestRequest request, string headerName)
        {
            var header = request.Parameters.FirstOrDefault(p =>
                p.Type == ParameterType.HttpHeader &&
                string.Equals(p.Name, headerName, StringComparison.OrdinalIgnoreCase));
            return header?.Value?.ToString();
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
        public void BasicAuthenticationMethod_Authenticate_SetsAsciiBase64AuthorizationHeader()
        {
            var method = new BasicAuthenticationMethod
            {
                Username = "elastic",
                Password = "secret"
            };
            var client = Substitute.For<IRestClient>();
            var request = new RestRequest("_bulk", Method.POST);
            var expected = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("elastic:secret"));

            method.Authenticate(client, request);

            GetHeaderValue(request, "Authorization").Should().Be(expected);
        }

        [Test]
        public void BasicAuthenticationMethod_CreateAuthenticationHeader_MatchesAuthenticateHeader()
        {
            var method = new BasicAuthenticationMethod
            {
                Username = "user",
                Password = "p@ss:word"
            };
            var expected = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("user:p@ss:word"));

            var headerValue = method.CreateAuthenticationHeader(new RequestData());

            headerValue.Should().Be(expected);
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
            var client = Substitute.For<IRestClient>();
            var request = new RestRequest("_bulk", Method.POST);

            method.Authenticate(client, request);

            GetHeaderValue(request, "Authorization").Should().Be("ApiKey cHJlLWVuY29kZWQta2V5");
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
            var client = Substitute.For<IRestClient>();
            var request = new RestRequest("_bulk", Method.POST);
            var expected = "ApiKey " + Convert.ToBase64String(Encoding.UTF8.GetBytes("my-id:my-k\u00e9y"));

            method.Authenticate(client, request);

            GetHeaderValue(request, "Authorization").Should().Be(expected);
        }

        [Test]
        public void AuthenticationMethodChooser_NoMethodAdded_IsNoOp()
        {
            var eventWriter = Substitute.For<IExternalEventWriter>();
            var chooser = new AuthenticationMethodChooser(eventWriter);
            var client = Substitute.For<IRestClient>();
            var request = new RestRequest("_bulk", Method.POST);

            chooser.Authenticate(client, request);

            request.Parameters.Should().BeEmpty();
        }

        [Test]
        public void AuthenticationMethodChooser_AddBasic_DelegatesToBasicMethod()
        {
            var chooser = new AuthenticationMethodChooser(Substitute.For<IExternalEventWriter>());
            chooser.AddBasic(new BasicAuthenticationMethod { Username = "u", Password = "p" });
            var request = new RestRequest("_bulk", Method.POST);

            chooser.Authenticate(Substitute.For<IRestClient>(), request);

            GetHeaderValue(request, "Authorization").Should().Be(
                "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("u:p")));
        }

        [Test]
        public void AuthenticationMethodChooser_AddApiKey_DelegatesToApiKeyMethod()
        {
            var chooser = new AuthenticationMethodChooser(Substitute.For<IExternalEventWriter>());
            chooser.AddApiKey(new ApiKeyAuthenticationMethod { ApiKeyBase64 = "YWJj" });
            var request = new RestRequest("_bulk", Method.POST);

            chooser.Authenticate(Substitute.For<IRestClient>(), request);

            GetHeaderValue(request, "Authorization").Should().Be("ApiKey YWJj");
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

            var client = Substitute.For<IRestClient>();
            client.BaseUrl.Returns(new Uri("https://search-domain.us-east-1.es.amazonaws.com"));
            var request = new RestRequest("_bulk", Method.POST);
            request.AddParameter("application/json", "{}\n", ParameterType.RequestBody);

            chooser.Authenticate(client, request);

            GetHeaderValue(request, "Authorization").Should().StartWith("AWS4-HMAC-SHA256 ");
            eventWriter.Received().Debug(typeof(Aws4SignerForAuthorizationHeader), Arg.Is<string>(s => s.Contains("CanonicalRequest:")));
        }

        [Test]
        public void AuthenticationMethodChooser_AddFilter_DelegatesToCustomAuthenticator()
        {
            var chooser = new AuthenticationMethodChooser(Substitute.For<IExternalEventWriter>());
            var custom = Substitute.For<IAuthenticator>();
            var client = Substitute.For<IRestClient>();
            var request = Substitute.For<IRestRequest>();

            chooser.AddFilter(custom);
            chooser.Authenticate(client, request);

            custom.Received(1).Authenticate(client, request);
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
            var client = Substitute.For<IRestClient>();
            client.BaseUrl.Returns(new Uri("https://search-test.eu-west-1.es.amazonaws.com"));
            const string body = "{\"index\":{\"_index\":\"logs\"}}\n{\"msg\":\"hello\"}\n";
            var request = new RestRequest("_bulk", Method.POST);
            request.AddParameter("application/json", body, ParameterType.RequestBody);

            var expectedBodyHash = Aws4SignerBase.ToHexString(
                Aws4SignerBase.CanonicalRequestHashAlgorithm.ComputeHash(Encoding.UTF8.GetBytes(body)),
                true);

            method.Authenticate(client, request);

            GetHeaderValue(request, Aws4SignerBase.X_Amz_Content_SHA256).Should().Be(expectedBodyHash);
            GetHeaderValue(request, "content-type").Should().Be("application/json");
            GetHeaderValue(request, Aws4SignerBase.X_Amz_Date).Should().MatchRegex(@"^\d{8}T\d{6}Z$");
            GetHeaderValue(request, "host").Should().BeNull();

            var authHeader = GetHeaderValue(request, "Authorization");
            authHeader.Should().MatchRegex(
                @"^AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/\d{8}/eu-west-1/es/aws4_request, " +
                @"SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date, " +
                @"Signature=[0-9a-f]{64}$");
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
    }
}
