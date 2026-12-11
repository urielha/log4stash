using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using log4net.Core;
using log4stash.Bulk;
using log4stash.ElasticClient;
using log4stash.ErrorHandling;
using log4stash.Extensions;
using log4stash.FileAccess;
using log4stash.LogEvent;
using log4stash.Timing;
using NSubstitute;
using NUnit.Framework;

namespace log4stash.UnitTests
{
    [TestFixture]
    class ElasticSearchAppenderTests
    {
        private IElasticClientFactory _elasticClientFactory;
        private IElasticsearchClient _elasticClient;
        private ITolerateCallsFactory _tolerateCallsFactory;
        private IIndexingTimer _timer;
        private ILogBulkSet _bulk;
        private ILogEventConverterFactory _logEventConverterFactory;
        private ILogEventConverter _logEventConverter;
        private IFileAccessor _fileAccessor;
        private IExternalEventWriter _eventWriter;
        private ElasticAppenderFilters _elasticFilters;

        [SetUp]
        public void Setup()
        {
            _elasticClientFactory = Substitute.For<IElasticClientFactory>();
            _elasticClient = Substitute.For<IElasticsearchClient>();
            _timer = Substitute.For<IIndexingTimer>();
            _tolerateCallsFactory = Substitute.For<ITolerateCallsFactory>();
            _bulk = Substitute.For<ILogBulkSet>();
            _logEventConverterFactory = Substitute.For<ILogEventConverterFactory>();
            _logEventConverter = Substitute.For<ILogEventConverter>();
            _elasticFilters = new ElasticAppenderFilters();
            _fileAccessor = Substitute.For<IFileAccessor>();
            _eventWriter = Substitute.For<IExternalEventWriter>();
            _elasticClientFactory.CreateClient(null, 0, false, false, _eventWriter, null).ReturnsForAnyArgs(_elasticClient);
            _logEventConverterFactory.Create(FixFlags.All, false).ReturnsForAnyArgs(_logEventConverter);
        }

        [TearDown]
        public void TearDown()
        {
            _elasticClient?.Dispose();
            _timer?.Dispose();
        }

        [Test]
        public void BULK_SHOULD_BE_RESET_WHEN_TIMER_ELAPSED()
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter);
            _bulk.ResetBulk().Returns(new List<InnerBulkOperation>());

            //Act
            _timer.Elapsed += Raise.Event<EventHandler>(this, null);

            //Assert
            _bulk.Received().ResetBulk();
        }

        [Test]
        public void EMPTY_BULK_IS_NOT_INDEXED_WHEN_TIMER_ELAPSES()
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter);
            _bulk.ResetBulk().Returns(new List<InnerBulkOperation>());

            //Act
            _timer.Elapsed += Raise.Event<EventHandler>(this, null);

            //Assert
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulk(null);
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulkAsync(null);
        }

        [Test]
        public void BULK_IS_INDEXED_ASYNC_WHEN_TIMER_ELAPSES()
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter);
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.IndexAsync = true;
            appender.ActivateOptions();

            //Act
            _timer.Elapsed += Raise.Event<EventHandler>(this, null);

            //Assert
            _elasticClient.Received().IndexBulkAsync(bulk);
        }

        [Test]
        public void BULK_IS_INDEXED_WHEN_TIMER_ELAPSES()
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter);
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.IndexAsync = false;
            appender.ActivateOptions();

            //Act   
            _timer.Elapsed += Raise.Event<EventHandler>(this, null);

            //Assert
            _elasticClient.Received().IndexBulk(bulk);
        }

        [Test]
        [TestCase(10)]
        [TestCase(100)]
        public void CALLS_TOLERATOR_CREATED_WHEN_PROPERTY_CHANGED(int numOfSeconds)
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter);
            appender.ActivateOptions();

            //Act   
            appender.TolerateLogLogInSec = numOfSeconds;

            //Assert
            _tolerateCallsFactory.Received().Create(numOfSeconds);
        }

        [Test]
        public void INDEX_BULK_ASYNC_EXCEPTION_IS_NOT_THROWN_IN_APPENDER()
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter) {IndexAsync = true};
            _elasticClient.WhenForAnyArgs(x => x.IndexBulkAsync(null)).Throw(new Exception());
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            //Act   
            //Assert
            _timer.Elapsed += Raise.Event<EventHandler>(this, null);
        }

        [Test]
        public void FAULTED_INDEX_BULK_ASYNC_TASK_LOGS_ERROR_WITHOUT_UNOBSERVED_EXCEPTION()
        {
            var exception = new InvalidOperationException("async failure");
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter) { IndexAsync = true };
            _elasticClient.IndexBulkAsync(Arg.Any<IEnumerable<InnerBulkOperation>>())
                .Returns(Task.FromException(exception));
            var bulk = new List<InnerBulkOperation> { new InnerBulkOperation() };
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            _timer.Elapsed += Raise.Event<EventHandler>(this, null);

            _eventWriter.Received(1).Error(typeof(ElasticSearchAppender), Arg.Any<string>(), exception);
        }

        [Test]
        public void INDEX_BULK_EXCEPTION_IS_NOT_THROWN_IN_APPENDER()
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter) {IndexAsync = false};
            _elasticClient.WhenForAnyArgs(x => x.IndexBulk(null)).Throw(new Exception());
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            //Act   
            //Assert
            _timer.Elapsed += Raise.Event<EventHandler>(this, null);
        }

        [Test]
        public void TEMPLATE_IS_NOT_PUT_WHEN_IS_NULL()
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Template = null
            };

            //Act   
            appender.ActivateOptions();

            //Assert
            _elasticClient.DidNotReceiveWithAnyArgs().PutTemplateRaw(null, null);
        }

        [Test]
        public void TEMPLATE_IS_NOT_PUT_WHEN_IS_NOT_VALID()
        {
            //Arrange
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Template = new TemplateInfo()
            };

            //Act   
            appender.ActivateOptions();

            //Assert
            _elasticClient.DidNotReceiveWithAnyArgs().PutTemplateRaw(null, null);
        }

        [Test]
        public void TEMPLATE_IS_PUT_WHEN_IS_VALID()
        {
            //Arrange
            var template = new TemplateInfo(_fileAccessor, _eventWriter)
            {
                FileName = "file",
                Name = "template"
            };
            var rawBody = "body";
            _fileAccessor.Exists("file").Returns(true);
            _fileAccessor.ReadAllText(template.FileName).Returns(rawBody);
            template.ActivateOptions();
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Template = template
            };

            //Act   
            appender.ActivateOptions();

            //Assert
            _elasticClient.Received().PutTemplateRaw(template.Name, rawBody);
        }

        [Test]
        public void BULK_IS_DROPPED_WHEN_OVERFLOW()
        {
            //Arrange
            const int bulkSize = 1;
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                DropEventsOverBulkLimit = true,
                BulkSize = bulkSize
            };
            _bulk.Count.Returns(bulkSize);
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            //Act   
            appender.DoAppend(new LoggingEvent(new LoggingEventData()));

            //Assert
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulk(null);
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulkAsync(null);
        }

        [Test]
        public void BULK_IS_INDEXED_WHEN_BULK_LIMIT_IS_REACHED()
        {
            //Arrange
            const int bulkSize = 1;
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                DropEventsOverBulkLimit = false,
                BulkSize = bulkSize,
                IndexAsync = false
            };
            _bulk.Count.Returns(bulkSize);
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            //Act   
            appender.DoAppend(new LoggingEvent(new LoggingEventData()));

            //Assert
            _elasticClient.Received().IndexBulk(bulk);
            //_elasticClient.DidNotReceiveWithAnyArgs().IndexBulkAsync(null);
        }

        [Test]
        public void BULK_IS_INDEXED_ASYNC_WHEN_BULK_LIMIT_IS_REACHED()
        {
            //Arrange
            const int bulkSize = 1;
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                DropEventsOverBulkLimit = false,
                BulkSize = bulkSize,
                IndexAsync = true
            };
            _bulk.Count.Returns(bulkSize);
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            //Act   
            appender.DoAppend(new LoggingEvent(new LoggingEventData()));

            //Assert
            _elasticClient.Received().IndexBulkAsync(bulk);
        }

        [Test]
        public void BULK_IS_NOT_INDEXED_WHEN_EVENT_IS_NULL()
        {
            //Arrange
            const int bulkSize = 1;
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                DropEventsOverBulkLimit = false,
                BulkSize = bulkSize
            };
            _bulk.Count.Returns(bulkSize);
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            //Act   
            appender.DoAppend((LoggingEvent) null);

            //Assert
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulk(null);
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulkAsync(null);
        }

        [Test]
        public void BULK_IS_NOT_INDEXED_WHEN_BULK_LIMIT_IS_ZERO()
        {
            //Arrange
            const int bulkSize = 0;
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                DropEventsOverBulkLimit = false,
                BulkSize = bulkSize,
            };
            _bulk.Count.Returns(bulkSize + 1);
            var bulk = new List<InnerBulkOperation> {new InnerBulkOperation()};
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            //Act   
            appender.DoAppend(new LoggingEvent(new LoggingEventData()));

            //Assert
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulk(null);
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulkAsync(null);
        }

        [Test]
        public void ACTIVATE_OPTIONS_ADDS_OPTIONAL_SERVER_WHEN_SERVER_AND_PORT_ARE_SET()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Server = "elastic.local",
                Port = 9200,
                Path = "/es"
            };

            appender.ActivateOptions();

            appender.Servers.Count.Should().Be(1);
            appender.Servers[0].Address.Should().Be("elastic.local");
            appender.Servers[0].Port.Should().Be(9200);
            appender.Servers[0].Path.Should().Be("/es");
        }

        [Test]
        public void ACTIVATE_OPTIONS_DOES_NOT_ADD_OPTIONAL_SERVER_WHEN_SERVER_OR_PORT_MISSING()
        {
            var appenderWithoutPort = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Server = "elastic.local",
                Port = 0
            };

            appenderWithoutPort.ActivateOptions();
            appenderWithoutPort.Servers.Count.Should().Be(0);

            var appenderWithoutServer = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Server = "",
                Port = 9200
            };

            appenderWithoutServer.ActivateOptions();
            appenderWithoutServer.Servers.Count.Should().Be(0);
        }

        [Test]
        public void ON_CLOSE_FLUSHES_BUFFERED_EVENTS_AND_DISPOSES_TIMER_AND_CLIENT()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                IndexAsync = false
            };
            var bulk = new List<InnerBulkOperation> { new InnerBulkOperation() };
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            appender.Close();

            _bulk.Received().ResetBulk();
            _elasticClient.Received().IndexBulk(bulk);
            _timer.Received().Dispose();
            _elasticClient.Received().Dispose();
        }

        [Test]
        public void ON_CLOSE_FORCES_SYNC_FLUSH_EVEN_WHEN_INDEX_ASYNC_IS_TRUE()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                IndexAsync = true
            };
            var bulk = new List<InnerBulkOperation> { new InnerBulkOperation() };
            _bulk.ResetBulk().Returns(bulk);
            appender.ActivateOptions();

            appender.Close();

            Received.InOrder(() =>
            {
                _timer.Dispose();
                _bulk.ResetBulk();
                _elasticClient.IndexBulk(bulk);
                _elasticClient.Dispose();
            });
            _elasticClient.DidNotReceiveWithAnyArgs().IndexBulkAsync(null);
        }

        [Test]
        public void ACTIVATE_OPTIONS_DISPOSES_PREVIOUS_CLIENT()
        {
            var firstClient = Substitute.For<IElasticsearchClient>();
            var secondClient = Substitute.For<IElasticsearchClient>();
            _elasticClientFactory.CreateClient(null, 0, false, false, _eventWriter, null)
                .ReturnsForAnyArgs(firstClient, secondClient);

            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter);

            appender.ActivateOptions();
            firstClient.DidNotReceive().Dispose();

            appender.ActivateOptions();
            firstClient.Received(1).Dispose();
            secondClient.DidNotReceive().Dispose();
        }

        [Test]
        public void ACTIVATE_OPTIONS_PROPAGATES_TIMEOUT_TO_WAIT_FOR_TIMER()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                TimeoutToWaitForTimer = 1234
            };

            appender.ActivateOptions();

            _timer.Received(1).WaitTimeout = 1234;
        }

        [Test]
        public void ACTIVATE_OPTIONS_REPLACES_OPTIONAL_SERVER_WHEN_CHANGED_AND_DEDUPLICATES_SAME()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Server = "localhost",
                Port = 9200,
                Path = "/es"
            };

            appender.ActivateOptions();
            appender.Servers.Should().HaveCount(1);

            // Same server with different casing and equivalent path formatting should not duplicate
            appender.Server = "LOCALHOST";
            appender.Path = "es/";
            appender.ActivateOptions();
            appender.Servers.Should().HaveCount(1);

            // Different path replaces the previous optional server
            appender.Path = "/es2";
            appender.ActivateOptions();
            appender.Servers.Should().HaveCount(1);
            appender.Servers[0].Path.Should().Be("/es2");

            // Different port replaces the previous optional server
            appender.Port = 9201;
            appender.ActivateOptions();
            appender.Servers.Should().HaveCount(1);
            appender.Servers[0].Port.Should().Be(9201);

            // Clearing Server removes the previously added optional server
            appender.Server = null;
            appender.ActivateOptions();
            appender.Servers.Should().BeEmpty();
        }

        [Test]
        public void ACTIVATE_OPTIONS_REPLACES_OPTIONAL_SERVER_WITHOUT_REMOVING_EXPLICIT_SERVERS()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Server = "optional-1",
                Port = 9201
            };
            appender.Servers.Add(new Configuration.ServerData { Address = "explicit-1", Port = 9200 });

            appender.ActivateOptions();
            appender.Servers.Should().HaveCount(2);

            appender.Server = "optional-2";
            appender.Port = 9202;
            appender.ActivateOptions();

            appender.Servers.Should().HaveCount(2);
            appender.Servers[0].Address.Should().Be("explicit-1");
            appender.Servers[1].Address.Should().Be("optional-2");
            appender.Servers[1].Port.Should().Be(9202);
        }

        [Test]
        public void ACTIVATE_OPTIONS_PASSES_ISOLATED_SERVERS_SNAPSHOT_TO_CLIENT()
        {
            var capturedCollections = new List<Configuration.IServerDataCollection>();
            _elasticClientFactory
                .CreateClient(Arg.Do<Configuration.IServerDataCollection>(s => capturedCollections.Add(s)),
                    Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<IExternalEventWriter>(), Arg.Any<Authentication.IAuthenticationMethod>())
                .Returns(_elasticClient);

            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Server = "server-1",
                Port = 9200
            };

            appender.ActivateOptions();
            appender.Server = "server-2";
            appender.Port = 9201;
            appender.ActivateOptions();

            capturedCollections.Should().HaveCount(2);
            capturedCollections[0].Should().NotBeSameAs(appender.Servers);
            capturedCollections[0].Count.Should().Be(1);
            capturedCollections[0][0].Address.Should().Be("server-1");
            capturedCollections[1].Count.Should().Be(1);
            capturedCollections[1][0].Address.Should().Be("server-2");
        }

        [Test]
        public void ACTIVATE_OPTIONS_WITH_NULL_SERVERS_INITIALIZES_COLLECTION_AND_ADDS_OPTIONAL_SERVER()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Servers = null,
                Server = "localhost",
                Port = 9200
            };

            Action act = () => appender.ActivateOptions();

            act.Should().NotThrow();
            appender.Servers.Should().NotBeNull();
            appender.Servers.Should().HaveCount(1);
            appender.Servers[0].Address.Should().Be("localhost");
            appender.Servers[0].Port.Should().Be(9200);
        }

        [Test]
        public void ACTIVATE_OPTIONS_WITH_NO_SERVERS_LOGS_WARNING()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter);

            appender.ActivateOptions();

            _eventWriter.Received(1).Warn(typeof(ElasticSearchAppender), Arg.Any<string>());
        }

        [Test]
        public void ACTIVATE_OPTIONS_DEDUPLICATES_NULL_AND_EMPTY_PATH()
        {
            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Server = "localhost",
                Port = 9200,
                Path = null
            };

            appender.ActivateOptions();
            appender.Path = "";
            appender.ActivateOptions();
            appender.Path = "/";
            appender.ActivateOptions();

            appender.Servers.Should().HaveCount(1);
        }

        [Test]
        public void TEMPLATE_WITH_USE_INDEX_TEMPLATE_TRUE_CALLS_PUT_INDEX_TEMPLATE_RAW()
        {
            var template = new TemplateInfo(_fileAccessor, _eventWriter)
            {
                FileName = "index-template.json",
                Name = "my-index-template",
                UseIndexTemplate = true
            };
            const string rawBody = "{\"index_patterns\":[\"logs-*\"]}";
            _fileAccessor.Exists(template.FileName).Returns(true);
            _fileAccessor.ReadAllText(template.FileName).Returns(rawBody);
            template.ActivateOptions();

            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Template = template
            };

            appender.ActivateOptions();

            _elasticClient.Received(1).PutIndexTemplateRaw(template.Name, rawBody);
            _elasticClient.DidNotReceiveWithAnyArgs().PutTemplateRaw(null, null);
            _eventWriter.DidNotReceiveWithAnyArgs().Error(null, null);
        }

        [Test]
        public void TEMPLATE_WITH_USE_INDEX_TEMPLATE_FALSE_CALLS_PUT_TEMPLATE_RAW()
        {
            var template = new TemplateInfo(_fileAccessor, _eventWriter)
            {
                FileName = "legacy-template.json",
                Name = "my-legacy-template",
                UseIndexTemplate = false
            };
            const string rawBody = "{\"template\":\"logs-*\"}";
            _fileAccessor.Exists(template.FileName).Returns(true);
            _fileAccessor.ReadAllText(template.FileName).Returns(rawBody);
            template.ActivateOptions();

            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Template = template
            };

            appender.ActivateOptions();

            _elasticClient.Received(1).PutTemplateRaw(template.Name, rawBody);
            _elasticClient.DidNotReceiveWithAnyArgs().PutIndexTemplateRaw(null, null);
        }

        [Test]
        public void INVALID_TEMPLATE_WITH_USE_INDEX_TEMPLATE_TRUE_IS_SKIPPED()
        {
            var template = new TemplateInfo(_fileAccessor, _eventWriter)
            {
                FileName = "missing.json",
                Name = "my-template",
                UseIndexTemplate = true
            };
            _fileAccessor.Exists(template.FileName).Returns(false);
            template.ActivateOptions();

            var appender = new ElasticSearchAppender(_elasticClientFactory, "index", "type", _timer,
                _tolerateCallsFactory,
                _bulk, _logEventConverterFactory, _elasticFilters, _fileAccessor, _eventWriter)
            {
                Template = template
            };

            appender.ActivateOptions();

            _elasticClient.DidNotReceiveWithAnyArgs().PutTemplateRaw(null, null);
            _elasticClient.DidNotReceiveWithAnyArgs().PutIndexTemplateRaw(null, null);
        }
    }
}