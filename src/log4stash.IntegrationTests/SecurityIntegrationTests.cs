using System;
using log4net.Core;
using log4stash.Authentication;
using log4stash.Configuration;
using NUnit.Framework;

namespace log4stash.IntegrationTests
{
    [TestFixture]
    public class SecurityIntegrationTests
    {
        private string _host;
        private int _port;
        private string _username;
        private string _password;
        private ElasticsearchTestClient _client;

        [OneTimeSetUp]
        public void FixtureSetup()
        {
            _host = Environment.GetEnvironmentVariable("ES_SECURE_HOST");
            _password = Environment.GetEnvironmentVariable("ES_PASSWORD");

            if (string.IsNullOrEmpty(_host) || string.IsNullOrEmpty(_password))
            {
                Assert.Ignore("Secured ES env vars (ES_SECURE_HOST, ES_PASSWORD) not configured");
            }

            var portEnv = Environment.GetEnvironmentVariable("ES_SECURE_PORT");
            _port = !string.IsNullOrEmpty(portEnv) && int.TryParse(portEnv, out var parsedPort) ? parsedPort : 9200;

            var usernameEnv = Environment.GetEnvironmentVariable("ES_USERNAME");
            _username = !string.IsNullOrEmpty(usernameEnv) ? usernameEnv : "elastic";

            _client = new ElasticsearchTestClient(
                new Uri(string.Format("https://{0}:{1}", _host, _port)),
                _username,
                _password,
                ignoreSslErrors: true);
        }

        [OneTimeTearDown]
        public void FixtureTearDown()
        {
            _client?.Dispose();
            _client = null;
        }

        [Test]
        public void Basic_authentication_indexes_event_with_valid_credentials()
        {
            var indexName = NewTestIndex();
            var appender = CreateAppender(indexName, allowSelfSignedCert: true);
            appender.AuthenticationMethod.AddBasic(new BasicAuthenticationMethod
            {
                Username = _username,
                Password = _password
            });

            try
            {
                appender.ActivateOptions();
                appender.DoAppend(CreateLoggingEvent("basic auth valid"));

                _client.RefreshIndex(indexName);
                var results = _client.Search(indexName);
                Assert.That(results.Total, Is.EqualTo(1));
            }
            finally
            {
                appender.Close();
                _client.DeleteIndex(indexName);
            }
        }

        [Test]
        public void Basic_authentication_fails_gracefully_with_invalid_credentials()
        {
            var indexName = NewTestIndex();
            var appender = CreateAppender(indexName, allowSelfSignedCert: true);
            appender.AuthenticationMethod.AddBasic(new BasicAuthenticationMethod
            {
                Username = _username,
                Password = "wrong-password-123!"
            });

            try
            {
                appender.ActivateOptions();
                Assert.DoesNotThrow(() => appender.DoAppend(CreateLoggingEvent("basic auth invalid")));

                _client.RefreshIndex(indexName);
                var results = _client.Search(indexName);
                Assert.That(results.Total, Is.EqualTo(0));
            }
            finally
            {
                appender.Close();
                _client.DeleteIndex(indexName);
            }
        }

        [Test]
        public void ApiKey_authentication_with_base64_encoded_key()
        {
            var indexName = NewTestIndex();
            var apiKey = _client.CreateApiKey("log4stash-test-encoded-" + Guid.NewGuid().ToString("N"));
            var appender = CreateAppender(indexName, allowSelfSignedCert: true);
            appender.AuthenticationMethod.AddApiKey(new ApiKeyAuthenticationMethod
            {
                ApiKeyBase64 = apiKey.Encoded
            });

            try
            {
                appender.ActivateOptions();
                appender.DoAppend(CreateLoggingEvent("api key base64"));

                _client.RefreshIndex(indexName);
                var results = _client.Search(indexName);
                Assert.That(results.Total, Is.EqualTo(1));
            }
            finally
            {
                appender.Close();
                _client.DeleteIndex(indexName);
            }
        }

        [Test]
        public void ApiKey_authentication_with_id_and_api_key()
        {
            var indexName = NewTestIndex();
            var apiKey = _client.CreateApiKey("log4stash-test-id-key-" + Guid.NewGuid().ToString("N"));
            var appender = CreateAppender(indexName, allowSelfSignedCert: true);
            appender.AuthenticationMethod.AddApiKey(new ApiKeyAuthenticationMethod
            {
                Id = apiKey.Id,
                ApiKey = apiKey.ApiKey
            });

            try
            {
                appender.ActivateOptions();
                appender.DoAppend(CreateLoggingEvent("api key id and key"));

                _client.RefreshIndex(indexName);
                var results = _client.Search(indexName);
                Assert.That(results.Total, Is.EqualTo(1));
            }
            finally
            {
                appender.Close();
                _client.DeleteIndex(indexName);
            }
        }

        [Test]
        public void Https_with_AllowSelfSignedServerCert_enabled_indexes_event()
        {
            var indexName = NewTestIndex();
            var appender = CreateAppender(indexName, allowSelfSignedCert: true);
            appender.AuthenticationMethod.AddBasic(new BasicAuthenticationMethod
            {
                Username = _username,
                Password = _password
            });

            try
            {
                appender.ActivateOptions();
                appender.DoAppend(CreateLoggingEvent("https self-signed allowed"));

                _client.RefreshIndex(indexName);
                var results = _client.Search(indexName);
                Assert.That(results.Total, Is.EqualTo(1));
            }
            finally
            {
                appender.Close();
                _client.DeleteIndex(indexName);
            }
        }

        [Test]
        public void Https_with_AllowSelfSignedServerCert_disabled_rejects_untrusted_cert_gracefully()
        {
            var indexName = NewTestIndex();
            var appender = CreateAppender(indexName, allowSelfSignedCert: false);
            appender.AuthenticationMethod.AddBasic(new BasicAuthenticationMethod
            {
                Username = _username,
                Password = _password
            });

            try
            {
                appender.ActivateOptions();
                Assert.DoesNotThrow(() => appender.DoAppend(CreateLoggingEvent("https self-signed rejected")));

                _client.RefreshIndex(indexName);
                var results = _client.Search(indexName);
                Assert.That(results.Total, Is.EqualTo(0));
            }
            finally
            {
                appender.Close();
                _client.DeleteIndex(indexName);
            }
        }

        private ElasticSearchAppender CreateAppender(string indexName, bool allowSelfSignedCert)
        {
            var appender = new ElasticSearchAppender
            {
                IndexName = indexName,
                BulkSize = 1,
                BulkIdleTimeout = -1,
                IndexAsync = false,
                Ssl = true,
                AllowSelfSignedServerCert = allowSelfSignedCert
            };
            appender.Servers.Add(new ServerData
            {
                Address = _host,
                Port = _port
            });
            return appender;
        }

        private static LoggingEvent CreateLoggingEvent(string message)
        {
            return new LoggingEvent(new LoggingEventData
            {
                LoggerName = nameof(SecurityIntegrationTests),
                Level = Level.Info,
                Message = message,
                TimeStampUtc = DateTime.UtcNow,
                Domain = "SecurityIntegrationTests"
            });
        }

        private static string NewTestIndex()
        {
            return "log_test_sec_" + Guid.NewGuid().ToString("N");
        }
    }
}
