using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using log4net;
using log4net.Config;
using log4net.Repository;
using log4stash.Configuration;
using NUnit.Framework;

namespace log4stash.IntegrationTests
{
    public class TestsSetup
    {
        public ElasticsearchTestClient Client;
        public readonly string TestIndex = "log_test_" + DateTime.Now.ToString("yyyy.MM.dd");
        private ILoggerRepository _repository;

        private ElasticAppenderFilters _defaultElasticFilters;
        private int _defaultBulkSize;
        private int _defaultBulkIdleTimeout;
        private bool _defaultIndexAsync;
        private bool _defaultDropEventsOverBulkLimit;
        private Dictionary<string, string> _defaultIndexOperationParams;
        private bool _defaultSerializeObjects;
        private TemplateInfo _defaultTemplate;

        [OneTimeSetUp]
        public void FixtureSetup()
        {
            var configFile = TestContext.Parameters["configFile"];
            if (string.IsNullOrEmpty(configFile))
            {
                configFile = "logConfig.xml";
            }

            _repository = LogManager.GetRepository(Assembly.GetCallingAssembly());
            XmlConfigurator.Configure(_repository, new FileInfo(configFile));

            var envHost = Environment.GetEnvironmentVariable("ES_HOST");
            var envPort = Environment.GetEnvironmentVariable("ES_PORT");

            string host = null;
            var port = 0;
            string path = null;

            QueryConfiguration(appender =>
            {
                appender.IndexName = TestIndex;

                var serverData = appender.Servers.Count > 0 ? appender.Servers.GetRandomServerData() : null;
                host = serverData?.Address ?? "127.0.0.1";
                port = serverData?.Port ?? 9200;
                path = serverData?.Path ?? string.Empty;

                if (!string.IsNullOrEmpty(envHost) || !string.IsNullOrEmpty(envPort))
                {
                    if (!string.IsNullOrEmpty(envHost))
                    {
                        host = envHost;
                    }

                    if (!string.IsNullOrEmpty(envPort) && int.TryParse(envPort, out var parsedPort))
                    {
                        port = parsedPort;
                    }

                    appender.Servers.Clear();
                    appender.Servers.Add(new ServerData
                    {
                        Address = host,
                        Port = port,
                        Path = path
                    });
                }

                _defaultElasticFilters = appender.ElasticFilters;
                _defaultBulkSize = appender.BulkSize;
                _defaultBulkIdleTimeout = appender.BulkIdleTimeout;
                _defaultIndexAsync = appender.IndexAsync;
                _defaultDropEventsOverBulkLimit = appender.DropEventsOverBulkLimit;
                _defaultIndexOperationParams = SnapshotIndexOperationParams(appender.IndexOperationParams);
                _defaultSerializeObjects = appender.SerializeObjects;
                _defaultTemplate = appender.Template;
            });

            Client = new ElasticsearchTestClient(new Uri(string.Format("http://{0}:{1}{2}", host, port, path)));
        }

        [OneTimeTearDown]
        public void FixtureTearDown()
        {
            if (Client == null) return;

            DeleteTestIndex();
            Client.Dispose();
            Client = null;
        }

        [SetUp]
        public void TestSetup()
        {
            DeleteTestIndex();
            QueryConfiguration(appender =>
            {
                appender.BulkSize = 1;
                appender.BulkIdleTimeout = -1;
            });
        }

        [TearDown]
        public void TestTearDown()
        {
            GlobalContext.Properties.Clear();
            ThreadContext.Properties.Clear();
            LogicalThreadContext.Properties.Clear();

            QueryConfiguration(appender =>
            {
                appender.ElasticFilters = _defaultElasticFilters;
                appender.BulkSize = _defaultBulkSize;
                appender.BulkIdleTimeout = _defaultBulkIdleTimeout;
                appender.IndexAsync = _defaultIndexAsync;
                appender.DropEventsOverBulkLimit = _defaultDropEventsOverBulkLimit;
                appender.IndexOperationParams = RestoreIndexOperationParams(_defaultIndexOperationParams);
                appender.SerializeObjects = _defaultSerializeObjects;
                appender.Template = _defaultTemplate;
            });
        }

        private void DeleteTestIndex()
        {
            if (Client == null) return;

            if (Client.IndexExists(TestIndex))
            {
                Client.DeleteIndex(TestIndex);
            }
        }

        private static Dictionary<string, string> SnapshotIndexOperationParams(IndexOperationParamsDictionary source)
        {
            var snapshot = new Dictionary<string, string>();
            if (source == null)
            {
                return snapshot;
            }

            foreach (var key in source.ToDictionary(new Dictionary<string, object>()).Keys)
            {
                if (source.TryGetValue(key, out var rawValue))
                {
                    snapshot[key] = rawValue;
                }
            }

            return snapshot;
        }

        private static IndexOperationParamsDictionary RestoreIndexOperationParams(Dictionary<string, string> snapshot)
        {
            var restored = new IndexOperationParamsDictionary();
            if (snapshot == null)
            {
                return restored;
            }

            foreach (var kvp in snapshot)
            {
                restored.AddParameter(new IndexOperationParam(kvp.Key, kvp.Value));
            }

            return restored;
        }

        protected void QueryConfiguration(Action<ElasticSearchAppender> action)
        {
            if (_repository == null) return;
            var appenders = _repository.GetAppenders();
            foreach (var appender in appenders)
            {
                var elsAppender = appender as ElasticSearchAppender;
                if (elsAppender == null || action == null) continue;
                action(elsAppender);
                elsAppender.ActivateOptions();
            }
        }
    }
}
