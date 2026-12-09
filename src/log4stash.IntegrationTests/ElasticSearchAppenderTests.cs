using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using log4net;
using log4net.Core;
using log4stash.Configuration;
using log4stash.Filters;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace log4stash.IntegrationTests
{
    [TestFixture]
    public class ElasticsearchAppenderTests : TestsSetup
    {
        private static readonly ILog _log = LogManager.GetLogger(typeof(ElasticsearchAppenderTests));

        [Test]
        public void Can_create_an_event_from_log4net()
        {
            _log.Info("loggingtest");

            Client.RefreshIndex(TestIndex);

            var searchResults =
                Client.Search(TestIndex, new { term = new { Message = "loggingtest" } });

            Assert.That(searchResults.Total, Is.EqualTo(1));
        }

        [Test]
        public void Log_With_Custom_Id()
        {
            string oldDocId = null;
            const string idSource = "IdSource";
            const string idKey = "_id";
            const string idValue = "TEST_ID";
            QueryConfiguration(appender =>
            {
                if (!appender.IndexOperationParams.TryGetValue(idKey, out oldDocId))
                {
                    oldDocId = null;
                }

                appender.IndexOperationParams.AddParameter(new IndexOperationParam(idKey, "%{" + idSource + "}"));
            });
            ThreadContext.Properties[idSource] = idValue;
            _log.Info("loggingtest");

            Client.RefreshIndex(TestIndex);

            var searchResults = Client.Search(TestIndex, new { ids = new { values = new[] { idValue } } });
            QueryConfiguration(appender =>
            {
                if (oldDocId == null)
                {
                    appender.IndexOperationParams.Remove(idKey);
                }
                else
                {
                    appender.IndexOperationParams.AddParameter(new IndexOperationParam(idKey, oldDocId));
                }
            });

            Assert.That(searchResults.Total, Is.EqualTo(1));
        }

        [Test]
        public void log_async_message()
        {
            bool originIndexAsync = false;
            QueryConfiguration(appender =>
            {
                originIndexAsync = appender.IndexAsync;
                appender.IndexAsync = true;
            });

            try
            {
                _log.Info("dummy async");

                SearchResult searchResults = null;
                WaitUntil(() =>
                {
                    Client.RefreshIndex(TestIndex);
                    searchResults = Client.Search(TestIndex);
                    return searchResults.Total >= 1;
                }, TimeSpan.FromSeconds(15));

                Assert.That(searchResults.Total, Is.EqualTo(1));
            }
            finally
            {
                QueryConfiguration(appender => { appender.IndexAsync = originIndexAsync; });
            }
        }

        [Test]
        public void Log_exception_string_without_object()
        {
            const string exceptionString = "Exception string";
            var eventData = new LoggingEventData
            {
                LoggerName = _log.Logger.Name,
                ExceptionString = exceptionString,
                Level = Level.Error,
                Message = "loggingtest",
                TimeStampUtc = DateTime.UtcNow,
                Domain = "Domain",
            };
            var loggingEvent = new LoggingEvent(eventData);

            _log.Logger.Repository.Log(loggingEvent);

            Client.RefreshIndex(TestIndex);

            var searchResults =
                Client.Search(TestIndex, new { term = new { Message = "loggingtest" } });

            Assert.That(searchResults.Total, Is.EqualTo(1));
            var doc = searchResults.Documents.First();
            Assert.That(doc["Exception"].ToString(), Is.EqualTo(exceptionString));
        }

        [Test]
        public void Can_add_and_remove_smart_values()
        {
            _log.Info("loggingtest");

            Client.RefreshIndex(TestIndex);

            var searchResults =
                Client.Search(TestIndex, new { term = new { Message = "loggingtest" } });

            Assert.That(searchResults.Total, Is.EqualTo(1));
            var doc = searchResults.Documents.First();
            Assert.That(doc["@type"], Is.Null);
            Assert.That(doc["SmartValue2"], Is.Not.Null);
            Assert.That(doc["SmartValue2"].ToString(), Is.EqualTo("the type is Special"));
        }

        [Test]
        public void Can_read_properties()
        {
            GlobalContext.Properties["globalDynamicProperty"] = "global";
            ThreadContext.Properties["threadDynamicProperty"] = "thread";
            LogicalThreadContext.Properties["logicalThreadDynamicProperty"] = "local thread";
            _log.Info("loggingtest");

            Client.RefreshIndex(TestIndex);
            var searchResults =
                Client.Search(TestIndex, new { term = new { Message = "loggingtest" } });

            Assert.That(searchResults.Total, Is.EqualTo(1));
            var firstEntry = searchResults.Documents.First();
            Assert.That(firstEntry["globalDynamicProperty"].ToString(), Is.EqualTo("global"));
            Assert.That(firstEntry["threadDynamicProperty"].ToString(), Is.EqualTo("thread"));
            Assert.That(firstEntry["logicalThreadDynamicProperty"].ToString(), Is.EqualTo("local thread"));
        }

        [Test]
        public void Properties_with_same_key()
        {
            var value = "level-value";
            log4net.LogicalThreadContext.Properties["Level"] = value;
            _log.Debug("debug kuku");

            Client.RefreshIndex(TestIndex);

            var searchResults = Client.Search(TestIndex, size: 1);

            Assert.That(searchResults.Total, Is.EqualTo(1));
            var doc = searchResults.Documents.First();

            Assert.That(doc["Level"].ToString(), Is.EqualTo(value));
        }

        [Test]
        public void Property_with_null_value()
        {
            log4net.LogicalThreadContext.Properties["NullProperty"] = null;
            _log.Debug("debug kuku");

            Client.RefreshIndex(TestIndex);

            var searchResults = Client.Search(TestIndex, size: 1);

            Assert.That(searchResults.Total, Is.EqualTo(1));
            var doc = searchResults.Documents.First();

            Assert.That(doc["NullProperty"].ToString(), Is.EqualTo(string.Empty));
        }

        [Test]
        [TestCase(new[] {",", " "}, new[] {":", "="}, "", false, TestName = "Can_read_KvFilter_properties: Regular1")]
        [TestCase(new[] {";", " "}, new[] {"~"}, "", false, TestName = "Can_read_KvFilter_properties: Regular2")]
        [TestCase(new[] {";"}, new[] {"="}, "", true,
            TestName =
                "Can_read_KvFilter_properties: No whiteSpace on fieldSplit causes the 'another ' key and raise spaces issue"
        )]
        [TestCase(new[] {";"}, new[] {"="}, " ", false,
            TestName = "Can_read_KvFilter_properties: No whiteSpace but with trimming, fix the 'another' key")]
        [TestCase(new[] {"\\|", " "}, new[] {"\\>"}, "", false,
            TestName = "Can_read_KvFilter_properties: Regex chars need to be escaped with backslash")]
        [TestCase(new[] {"\n"}, new[] {":"}, " ", false, TestName = "Can_read_KvFilter_properties: NewLine")]
        public void Can_read_KvFilter_properties(string[] fieldSplit, string[] valueSplit, string trim,
            bool expectAnotherToBeNull)
        {
            ElasticAppenderFilters oldFilters = null;
            QueryConfiguration(appender =>
            {
                oldFilters = appender.ElasticFilters;
                var newFilters = new ElasticAppenderFilters();

                newFilters.AddFilter(new KvFilter()
                {
                    FieldSplit = string.Join("", fieldSplit),
                    ValueSplit = string.Join("", valueSplit),
                    TrimKey = trim,
                    TrimValue = trim
                });
                appender.ElasticFilters = newFilters;
            });

            _log.InfoFormat(
                "this is message{1}key{0}value{1}another {0} 'another'{1}object{0}[this is object :)]",
                valueSplit[0].TrimStart('\\'), fieldSplit[0].TrimStart('\\'));

            Client.RefreshIndex(TestIndex);
            var searchResults = Client.Search(TestIndex, size: 1);

            var entry = searchResults.Documents.First();

            QueryConfiguration(appender => appender.ElasticFilters = oldFilters);

            Assert.That(entry["key"], Is.Not.Null);
            Assert.That(entry["key"].ToString(), Is.EqualTo("value"));

            Assert.That(entry["object"], Is.Not.Null);
            Assert.That(entry["object"].ToString(), Is.EqualTo("this is object :)"));

            if (entry["another"] == null)
            {
                Assert.That(expectAnotherToBeNull, Is.True, "only on the spaces issues test this 'another' should be null");
            }
            else
            {
                Assert.That(entry["another"].ToString(), Is.EqualTo("another"));
            }
        }

        [Test]
        public void Can_read_grok_propertis()
        {
            var newGuid = Guid.NewGuid();
            _log.Error("error! name is UnknownError and guid " + newGuid);

            Client.RefreshIndex(TestIndex);
            var res = Client.Search(TestIndex, size: 1);
            var doc = res.Documents.First();
            Assert.That(doc["name"].ToString(), Is.EqualTo("UnknownError"));
            Assert.That(doc["the_guid"].ToString(), Is.EqualTo(newGuid.ToString()));
            Assert.That(doc["0"], Is.Null.Or.Empty);
        }

        [Test]
        public void Can_convert_to_Array_filter()
        {
            _log.Info("someIds=[123, 124 ,125 , 007] anotherIds=[33]");

            Client.RefreshIndex(TestIndex);

            var res = Client.Search(TestIndex, size: 1);
            var doc = res.Documents.First();
            Assert.That(doc["someIds"].HasValues, Is.True);
            Assert.That(doc["someIds"].Values<string>().ToArray(), Does.Contain("123"));
            Assert.That(doc["anotherIds"].HasValues, Is.True);
            Assert.That(doc["anotherIds"].Values<string>().First(), Is.EqualTo("33"));
        }

        [Test]
        public void convert_filter_to_string()
        {
            var sp = new StringProducer();
            log4net.GlobalContext.Properties["shouldBeString"] = sp;
            _log.Debug("dummy");

            Client.RefreshIndex(TestIndex);

            var res = Client.Search(TestIndex, size: 1);
            var doc = res.Documents.First();

            Assert.That(doc["shouldBeString"].Value<string>(), Is.EqualTo(sp.GetInnerGuid()));
        }

        [Test]
        public void can_parse_log4net_context_stacks()
        {
            const string sourceKey = "UserName";

            ElasticAppenderFilters oldFilters = null;
            QueryConfiguration(appender =>
            {
                oldFilters = appender.ElasticFilters;
                var newFilters = new ElasticAppenderFilters();
                var convert = new ConvertFilter();
                convert.AddToString(sourceKey);

                var toArray = new ConvertToArrayFilter {SourceKey = sourceKey};
                convert.AddToArray(toArray);
                newFilters.AddConvert(convert);
                appender.ElasticFilters = newFilters;
            });

            try
            {
                LogicalThreadContext.Stacks[sourceKey].Push("name1");
                LogicalThreadContext.Stacks[sourceKey].Push("name2");
                _log.Info("hi");

                Client.RefreshIndex(TestIndex);

                var res = Client.Search(TestIndex, size: 1);
                var doc = res.Documents.First();
                var usrName = doc[sourceKey];
                Assert.That(usrName, Is.Not.Null);
                Assert.That(usrName[0].Value<string>(), Is.EqualTo("name1"));
                Assert.That(usrName[1].Value<string>(), Is.EqualTo("name2"));
            }
            finally
            {
                LogicalThreadContext.Stacks[sourceKey].Clear();
                QueryConfiguration(appender => { appender.ElasticFilters = oldFilters; });
            }
        }

        [Test]
        [TestCase(false, "_", TestName = "parse_json_string_as_object2: Should preserve json structure")]
        [TestCase(true, "_", TestName = "parse_json_string_as_object2: Should flatten the json")]
        [TestCase(true, "S", TestName = "parse_json_string_as_object2: Should flatten the json with 'S' separator")]
        public void parse_json_string_as_object(bool flatten, string separator = "_")
        {
            const string sourceKey = "jsonObject";
            ElasticAppenderFilters oldFilters = null;
            QueryConfiguration(appender =>
            {
                oldFilters = appender.ElasticFilters;
                var newFilters = new ElasticAppenderFilters();
                newFilters.AddFilter(new JsonFilter()
                    {FlattenJson = flatten, Separator = separator, SourceKey = sourceKey});
                appender.ElasticFilters = newFilters;
            });
            var jObject = new JObject
            {
                {"key", "value\r\nnewline"},
                {
                    "Data",
                    new JObject {{"Type", "Url"}, {"Host", "localhost"}, {"Array", new JArray(Enumerable.Range(0, 5))}}
                }
            };
            log4net.LogicalThreadContext.Properties[sourceKey] = jObject.ToString();
            _log.Info("logging jsonObject");

            Client.RefreshIndex(TestIndex);
            var res = Client.Search(TestIndex, size: 1);
            var doc = res.Documents.First();

            QueryConfiguration(appender => { appender.ElasticFilters = oldFilters; });

            JToken actualObj;
            string key;
            string dataType;
            string dataHost;
            string dataArrayFirst;
            string dataArrayLast;
            if (flatten)
            {
                actualObj = doc;
                key = actualObj["key"].ToString();
                dataType = actualObj["Data" + separator + "Type"].ToString();
                dataHost = actualObj["Data" + separator + "Host"].ToString();
                dataArrayFirst = actualObj["Data" + separator + "Array" + separator + "0"].ToString();
                dataArrayLast = actualObj["Data" + separator + "Array" + separator + "4"].ToString();
            }
            else
            {
                actualObj = doc[sourceKey];
                key = actualObj["key"].ToString();
                dataType = actualObj["Data"]["Type"].ToString();
                dataHost = actualObj["Data"]["Host"].ToString();
                dataArrayFirst = actualObj["Data"]["Array"][0].ToString();
                dataArrayLast = actualObj["Data"]["Array"][4].ToString();
            }

            Assert.That(actualObj, Is.Not.Null);
            Assert.That(key, Is.EqualTo("value\r\nnewline"));
            Assert.That(dataType, Is.EqualTo("Url"));
            Assert.That(dataHost, Is.EqualTo("localhost"));
            Assert.That(dataArrayFirst, Is.EqualTo("0"));
            Assert.That(dataArrayLast, Is.EqualTo("4"));
        }

        [Test]
        [TestCase(false, TestName = "parse_xml_string_as_object2: Should preserve xml structure in json format")]
        [TestCase(true, TestName = "parse_xml_string_as_object2: Should flatten the xml")]
        public void parse_xml_string_as_object(bool flatten)
        {
            const string separator = "_";
            const string sourceKey = "xmlObject";
            ElasticAppenderFilters oldFilters = null;

            QueryConfiguration(appender =>
            {
                oldFilters = appender.ElasticFilters;
                var newFilters = new ElasticAppenderFilters();
                newFilters.AddFilter(new XmlFilter
                    {SourceKey = sourceKey, FlattenXml = flatten, Separator = separator});
                appender.ElasticFilters = newFilters;
            });

            var xmlDoc = new XmlDocument();
            var parentNode = xmlDoc.CreateElement("Parent");
            var parentAttribute = xmlDoc.CreateAttribute("key");
            parentAttribute.Value = "value\r\nnewline";
            parentNode.Attributes.Append(parentAttribute);
            xmlDoc.AppendChild(parentNode);
            foreach (var i in Enumerable.Range(0, 5))
            {
                var childNode = xmlDoc.CreateElement("Child");
                var childAttribute = xmlDoc.CreateAttribute("id");
                childAttribute.Value = i.ToString();
                childNode.Attributes.Append(childAttribute);
                parentNode.AppendChild(childNode);
            }

            var xmlString = ConvertXmlToString(xmlDoc);
            LogicalThreadContext.Properties[sourceKey] = xmlString;
            _log.Info("logging xmlObject");

            Client.RefreshIndex(TestIndex);

            var res = Client.Search(TestIndex, size: 1);
            var doc = res.Documents.First();

            QueryConfiguration(appender => { appender.ElasticFilters = oldFilters; });

            if (flatten)
            {
                Assert.That(doc, Is.Not.Null);
                Assert.That(doc["Parent" + separator + "@key"].ToString(), Is.EqualTo("value\r\nnewline"));
                Assert.That(doc["Parent" + separator + "Child" + separator + "0" + separator + "@id"].ToString(),
                    Is.EqualTo("0"));
                Assert.That(doc["Parent" + separator + "Child" + separator + "1" + separator + "@id"].ToString(),
                    Is.EqualTo("1"));
            }
            else
            {
                var jsonObject = doc[sourceKey];
                Assert.That(jsonObject, Is.Not.Null);
                Assert.That(jsonObject["Parent"]["@key"].Value<string>(), Is.EqualTo("value\r\nnewline"));
                var arr = jsonObject["Parent"]["Child"].ToArray();
                foreach (var i in Enumerable.Range(0, 5))
                {
                    Assert.That(arr[i]["@id"].Value<int>(), Is.EqualTo(i));
                }
            }
        }

        [Test]
        public void DropEventsOverBulkLimit()
        {
            const int timeout = 1000;
            int oldBulkSize = 0;
            int oldTimeout = 0;
            QueryConfiguration(appender =>
            {
                appender.DropEventsOverBulkLimit = true;
                oldBulkSize = appender.BulkSize;
                oldTimeout = appender.BulkIdleTimeout;
                appender.BulkSize = 1;
                appender.BulkIdleTimeout = timeout;
            });

            try
            {
                for (int i = 0; i < 10; i++)
                {
                    _log.Info("info...");
                }

                SearchResult res = null;
                WaitUntil(() =>
                {
                    Client.RefreshIndex(TestIndex);
                    res = Client.Search(TestIndex);
                    return res.Total >= 1;
                }, TimeSpan.FromSeconds(15));

                Thread.Sleep(timeout + 200);
                Client.RefreshIndex(TestIndex);
                res = Client.Search(TestIndex);

                Assert.That(res.Total, Is.EqualTo(1));
            }
            finally
            {
                QueryConfiguration(appender =>
                {
                    appender.DropEventsOverBulkLimit = false;
                    appender.BulkSize = oldBulkSize;
                    appender.BulkIdleTimeout = oldTimeout;
                });
            }
        }

        [Test]
        public void Can_upload_and_apply_composable_index_template()
        {
            var templateName = "log4stash_test_composable_" + Guid.NewGuid().ToString("N");
            try
            {
                QueryConfiguration(appender =>
                {
                    appender.Template = new TemplateInfo
                    {
                        Name = templateName,
                        FileName = "template.composable.json",
                        UseIndexTemplate = true
                    };
                    appender.Template.ActivateOptions();
                });

                Assert.That(Client.IndexTemplateExists(templateName), Is.True);

                ThreadContext.Properties["CustomKeywordField"] = "exact_keyword_value";
                _log.Info("composable template test");

                Client.RefreshIndex(TestIndex);

                var mapping = Client.GetIndexMapping(TestIndex);
                Assert.That(mapping, Is.Not.Null);
                var fieldType = mapping[TestIndex]?["mappings"]?["properties"]?["CustomKeywordField"]?["type"]?.Value<string>();
                Assert.That(fieldType, Is.EqualTo("keyword"));
            }
            finally
            {
                QueryConfiguration(appender => { appender.Template = null; });
                Client.DeleteIndexTemplate(templateName);
            }
        }

        [Test]
        public void Bulk_flushes_at_bulk_size_and_on_idle_timeout()
        {
            QueryConfiguration(appender =>
            {
                appender.BulkSize = 3;
                appender.BulkIdleTimeout = 500;
            });

            _log.Info("bulk event 1");
            _log.Info("bulk event 2");
            _log.Info("bulk event 3");

            Client.RefreshIndex(TestIndex);
            Assert.That(Client.Search(TestIndex).Total, Is.EqualTo(3));

            _log.Info("bulk event 4");
            _log.Info("bulk event 5");

            SearchResult searchResults = null;
            WaitUntil(() =>
            {
                Client.RefreshIndex(TestIndex);
                searchResults = Client.Search(TestIndex);
                return searchResults.Total >= 5;
            }, TimeSpan.FromSeconds(15));

            Assert.That(searchResults.Total, Is.EqualTo(5));
        }

        [Test]
        public void Log_exception_object_serializes_exception_and_inner_exception()
        {
            Exception captured = null;
            try
            {
                var inner = new ArgumentException("inner arg error");
                var outer = new InvalidOperationException("outer op error", inner);
                outer.Data["CustomKey"] = "CustomVal";
                throw outer;
            }
            catch (Exception ex)
            {
                captured = ex;
            }

            _log.Error("with exception", captured);

            Client.RefreshIndex(TestIndex);

            var searchResults = Client.Search(TestIndex, size: 1);
            Assert.That(searchResults.Total, Is.EqualTo(1));
            var doc = searchResults.Documents.First();

            Assert.That(doc["Exception"], Is.Not.Null);
            Assert.That(doc["Exception"].ToString(), Does.Contain("outer op error"));

            var exObj = doc["ExceptionObject"];
            Assert.That(exObj, Is.Not.Null);
            Assert.That(exObj["Type"]?.Value<string>(), Is.EqualTo(typeof(InvalidOperationException).FullName));
            Assert.That(exObj["Message"]?.Value<string>(), Is.EqualTo("outer op error"));
            Assert.That(exObj["InnerException"]?["Message"]?.Value<string>(), Is.EqualTo("inner arg error"));
            Assert.That(exObj["Data"]?["CustomKey"]?.Value<string>(), Is.EqualTo("CustomVal"));
        }

        [Test]
        public void SerializeObjects_controls_MessageObject_indexing()
        {
            QueryConfiguration(appender => { appender.SerializeObjects = true; });
            _log.Info(new TestLogPayload { OrderId = 42, Customer = "Alice" });

            Client.RefreshIndex(TestIndex);
            var enabledResults = Client.Search(TestIndex, size: 1);
            Assert.That(enabledResults.Total, Is.EqualTo(1));
            var enabledDoc = enabledResults.Documents.First();
            Assert.That(enabledDoc["MessageObject"], Is.Not.Null);
            Assert.That(enabledDoc["MessageObject"]["OrderId"]?.Value<int>(), Is.EqualTo(42));
            Assert.That(enabledDoc["MessageObject"]["Customer"]?.Value<string>(), Is.EqualTo("Alice"));

            Client.DeleteIndex(TestIndex);

            QueryConfiguration(appender => { appender.SerializeObjects = false; });
            _log.Info(new TestLogPayload { OrderId = 99, Customer = "Bob" });

            Client.RefreshIndex(TestIndex);
            var disabledResults = Client.Search(TestIndex, size: 1);
            Assert.That(disabledResults.Total, Is.EqualTo(1));
            var disabledDoc = disabledResults.Documents.First();
            Assert.That(disabledDoc["MessageObject"], Is.Null);
        }

        [Test]
        public void Can_log_with_multi_server_configuration()
        {
            List<IServerData> originalServers = null;
            QueryConfiguration(appender =>
            {
                originalServers = appender.Servers.ToList();
                var primary = originalServers.First();
                var secondaryAddress = ResolveAlternateAddress(primary.Address);

                appender.Servers.Clear();
                appender.Servers.Add(new ServerData
                {
                    Address = primary.Address,
                    Port = primary.Port,
                    Path = primary.Path
                });
                appender.Servers.Add(new ServerData
                {
                    Address = secondaryAddress,
                    Port = primary.Port,
                    Path = primary.Path
                });
            });

            try
            {
                for (int i = 0; i < 4; i++)
                {
                    _log.Info("multi server event " + i);
                }

                Client.RefreshIndex(TestIndex);
                var searchResults = Client.Search(TestIndex);
                Assert.That(searchResults.Total, Is.EqualTo(4));
            }
            finally
            {
                if (originalServers != null)
                {
                    QueryConfiguration(appender =>
                    {
                        appender.Servers.Clear();
                        foreach (var server in originalServers)
                        {
                            appender.Servers.Add(server);
                        }
                    });
                }
            }
        }

        [Test]
        public void Unreachable_server_does_not_throw_to_caller()
        {
            List<IServerData> originalServers = null;
            int originalTimeout = 10000;
            QueryConfiguration(appender =>
            {
                originalServers = appender.Servers.ToList();
                originalTimeout = appender.ElasticSearchTimeout;
                appender.ElasticSearchTimeout = 500;
                appender.Servers.Clear();
                appender.Servers.Add(new ServerData
                {
                    Address = "127.0.0.1",
                    Port = 1
                });
            });

            try
            {
                Assert.DoesNotThrow(() => _log.Info("unreachable server event"));
            }
            finally
            {
                if (originalServers != null)
                {
                    QueryConfiguration(appender =>
                    {
                        appender.ElasticSearchTimeout = originalTimeout;
                        appender.Servers.Clear();
                        foreach (var server in originalServers)
                        {
                            appender.Servers.Add(server);
                        }
                    });
                }
            }
        }

        private static bool WaitUntil(Func<bool> condition, TimeSpan timeout, int pollIntervalMs = 150)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (condition())
                {
                    return true;
                }

                if (sw.Elapsed >= timeout)
                {
                    return false;
                }

                Thread.Sleep(pollIntervalMs);
            }
        }

        private static string ResolveAlternateAddress(string address)
        {
            if (string.Equals(address, "127.0.0.1", StringComparison.OrdinalIgnoreCase))
            {
                return "localhost";
            }

            if (string.Equals(address, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                return "127.0.0.1";
            }

            var ipv4 = Dns.GetHostAddresses(address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 != null && !string.Equals(ipv4.ToString(), address, StringComparison.OrdinalIgnoreCase))
            {
                return ipv4.ToString();
            }

            return address.ToUpperInvariant();
        }

        private class TestLogPayload
        {
            public int OrderId { get; set; }
            public string Customer { get; set; }
        }

        [Test]
        [NUnit.Framework.Ignore("the build agent have problems on running performance")]
        public void Performance()
        {
            ElasticAppenderFilters oldFilters = null;
            QueryConfiguration(appender =>
            {
                appender.BulkSize = 4000;
                appender.BulkIdleTimeout = -1;
                oldFilters = appender.ElasticFilters;
                var newFilters = new ElasticAppenderFilters();
                newFilters.AddFilter(new GrokFilter()
                    {Pattern = "testNum: {INT:testNum}, name is {WORD:name} and guid {UUID:guid}"});
                appender.ElasticFilters = newFilters;
            });

            PerformanceTests.Test(1, 32000);

            QueryConfiguration(appender => appender.ElasticFilters = oldFilters);
        }

        private static string ConvertXmlToString(XmlDocument xmlDoc)
        {
            using (var stringWriter = new StringWriter())
            {
                using (var xmlWriter = XmlWriter.Create(stringWriter))
                {
                    xmlDoc.WriteContentTo(xmlWriter);
                    xmlWriter.Flush();
                    return stringWriter.GetStringBuilder().ToString();
                }
            }
        }
    }

    static class PerformanceTests
    {
        private static readonly ILog Logger = LogManager.GetLogger(typeof(ElasticSearchAppender));

        public static void Test(int numberOfTasks, int numberOfCycles)
        {
            var tasks = new List<Task>();
            for (int i = 0; i < numberOfTasks; i++)
            {
                int i1 = i;
                tasks.Add(Task.Run(() => Runner(i1, numberOfCycles)));
            }

            Task.WaitAll(tasks.ToArray());
        }

        private static void Runner(int t, int numberOfCycles)
        {
            log4net.ThreadContext.Properties["taskNumber"] = t;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < numberOfCycles; i++)
            {
                Logger.InfoFormat("testNum: {0}, name is someName and guid {1}", i, Guid.NewGuid());
            }

            sw.Stop();

            Console.WriteLine("Ellapsed: {0}, numPerSec: {1}",
                sw.ElapsedMilliseconds, numberOfCycles / (sw.ElapsedMilliseconds / (double) 1000));
        }
    }

    public class StringProducer
    {
        private readonly string _guid;

        public string GetInnerGuid()
        {
            return _guid;
        }

        public StringProducer()
        {
            _guid = Guid.NewGuid().ToString();
        }

        public override string ToString()
        {
            return _guid;
        }
    }
}