using System;
using System.Collections.Generic;
using FluentAssertions;
using log4stash.Extensions;
using log4stash.Filters;
using log4stash.InnerExceptions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

namespace log4stash.UnitTests
{
    class FiltersTests
    {
        [Test]
        public void ADD_VALUE_FILTER_SHOULD_ADD_VALUE_TO_EMPTY_EVENT()
        {
            //Arrange
            const string key = "key";
            const string value = "value";
            var filter = new AddValueFilter {Key = key, Value = value, Overwrite = true};
            var eventProperties = new Dictionary<string, object>();

            //Act
            filter.PrepareEvent(eventProperties);

            //Assert
            eventProperties[key].Should().Be(value);
        }

        [Test]
        public void ADD_VALUE_FILTER_SHOULD_NOT_OVERRIDE_VALUE_WHEN_NOT_ALLOWED()
        {
            //Arrange
            const string key = "key";
            const string value = "value";
            const string value2 = "value2";
            var filter = new AddValueFilter {Key = key, Value = value, Overwrite = false};
            var eventProperties = new Dictionary<string, object> {{key, value2}};

            //Act
            filter.PrepareEvent(eventProperties);

            //Assert
            ((IEnumerable<object>) eventProperties[key]).Should().BeEquivalentTo(new object[] {value2, value});
        }

        [Test]
        public void ADD_VALUE_FILTER_SHOULD_OVERRIDE_VALUE_WHEN_ALLOWED()
        {
            //Arrange
            const string key = "key";
            const string value = "value";
            const string value2 = "value2";
            var filter = new AddValueFilter {Key = key, Value = value, Overwrite = true};
            var eventProperties = new Dictionary<string, object> {{key, value2}};

            //Act
            filter.PrepareEvent(eventProperties);

            //Assert
            eventProperties[key].Should().Be(value);
        }

        [Test]
        public void CONVERT_FILTER_SHOULD_USE_TO_STRING_ON_CORRECT_KEY()
        {
            //Arrange
            var filter = new ConvertFilter();
            const string key = "key";
            const string stringValue = "hello";
            filter.AddToString(key);
            var obj = new MockEventObject(stringValue);
            var eventProperties = new Dictionary<string, object> {{key, obj}};

            //Act
            filter.PrepareEvent(eventProperties);

            //Assert
            eventProperties[key].Should().Be(stringValue);
        }

        [Test]
        public void CONVERT_FILTER_SHOULD_USE_TO_LOWER_ON_CORRECT_KEY()
        {
            //Arrange
            var filter = new ConvertFilter();
            const string key = "key";
            const string value = "HELLO";
            filter.AddToLower(key);
            var eventProperties = new Dictionary<string, object> {{key, value}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[key].Should().Be("hello");
        }

        [Test]
        public void CONVERT_FILTER_SHOULD_USE_TO_UPPER_ON_CORRECT_KEY()
        {
            //Arrange
            var filter = new ConvertFilter();
            const string key = "key";
            const string value = "hello";
            filter.AddToUpper(key);
            var eventProperties = new Dictionary<string, object> {{key, value}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[key].Should().Be("HELLO");
        }

        [Test]
        public void CONVERT_FILTER_SHOULD_USE_TO_INT_ON_CORRECT_KEY()
        {
            //Arrange
            var filter = new ConvertFilter();
            const string key = "key";
            const string value = "111";
            filter.AddToInt(key);
            var eventProperties = new Dictionary<string, object> {{key, value}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[key].Should().Be(111);
        }

        [Test]
        public void CONVERT_FILTER_SHOULD_RETURN_VALUE_ITSELF_WHEN_VALUE_IS_INT()
        {
            //Arrange
            var filter = new ConvertFilter();
            const string key = "key";
            const int value = 111;
            filter.AddToInt(key);
            var eventProperties = new Dictionary<string, object> {{key, value}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[key].Should().Be(value);
        }

        [Test]
        public void CONVERT_FILTER_SHOULD_RETURN_ZERO_ON_TO_INT_WHEN_VALUE_IS_NOT_A_NUMBER()
        {
            //Arrange
            var filter = new ConvertFilter();
            const string key = "key";
            const string value = "hello";
            filter.AddToInt(key);
            var eventProperties = new Dictionary<string, object> {{key, value}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[key].Should().Be(0);
        }

        [Test]
        [TestCase(",.", "1,2.3", new[] {"1", "2", "3"})]
        [TestCase(",", "1,2.3", new[] {"1", "2.3"})]
        public void CONVERT_TO_ARRAY_FILTER_SHOULD_RETURN_SPLIT_ARRAY(string separators, string value,
            string[] expected)
        {
            //Arrange
            const string key = "key";
            var filter = new ConvertToArrayFilter {SourceKey = key, Seperators = separators};
            var eventProperties = new Dictionary<string, object> {{key, value}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[key].Should().BeEquivalentTo(expected);
        }

        [Test]
        public void CONVERT_TO_ARRAY_FILTER_SHOULD_NOT_CONVERT_WHEN_VALUE_IS_NOT_STRING()
        {
            //Arrange
            const string key = "key";
            var value = new object();
            var filter = new ConvertToArrayFilter {SourceKey = key, Seperators = ","};
            var eventProperties = new Dictionary<string, object> {{key, value}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[key].Should().Be(value);
        }

        [Test]
        public void RENAME_FILTER_SHOULD_RENAME_CORRECT_KEY()
        {
            //Arrange
            const string sourceKey = "source";
            const string destinationKey = "destination";
            var value = new object();
            var filter = new RenameKeyFilter {Key = sourceKey, RenameTo = destinationKey, Overwrite = false};
            var eventProperties = new Dictionary<string, object> {{sourceKey, value}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[destinationKey].Should().Be(value);
            eventProperties.ContainsKey(sourceKey).Should().BeFalse();
        }

        [Test]
        public void RENAME_FILTER_SHOULD_RENAME_CORRECT_KEY_AND_OVERWRITE()
        {
            //Arrange
            const string sourceKey = "source";
            const string destinationKey = "destination";
            var value = new object();
            var value2 = new object();
            var filter = new RenameKeyFilter {Key = sourceKey, RenameTo = destinationKey, Overwrite = true};
            var eventProperties = new Dictionary<string, object> {{sourceKey, value}, {destinationKey, value2}};

            //Act
            filter.PrepareEvent(eventProperties);

            //value
            eventProperties[destinationKey].Should().Be(value);
            eventProperties.ContainsKey(sourceKey).Should().BeFalse();
        }

        [Test]
        public void REMOVE_KEY_FILTER_SHOULD_REMOVE_FIELD_FROM_EVENT()
        {
            //Arrange
            const string key = "key";
            var filter = new RemoveKeyFilter {Key = key};
            var eventProperties = new Dictionary<string, object> {{key, null}};

            //Act
            filter.PrepareEvent(eventProperties);

            //Assert
            eventProperties.ContainsKey(key).Should().BeFalse();
        }

        [Test]
        public void JSON_FILTER_SHOULD_SET_KEY_WITH_COMPLETE_TOKEN_WHEN_FLATTEN_IS_DISABLED()
        {
            //Arrange
            const string key = "key";
            var filter = new JsonFilter() {SourceKey = key, FlattenJson = false};
            var eventProperties = new Dictionary<string, object> {{key, "{ \"prop\": \"value\"}"}};

            //Act
            filter.PrepareEvent(eventProperties);

            //Assert
            ((JToken)eventProperties[key])["prop"].Value<string>().Should().Be("value");
        }

        [Test]
        public void JSON_FILTER_SHOULD_FLATTEN_JSON()
        {
            //Arrange
            const string key = "key";
            var filter = new JsonFilter() { SourceKey = key, FlattenJson = true };
            var eventProperties = new Dictionary<string, object> { { key, "{ \"prop\": \"value\"}" } };

            //Act
            filter.PrepareEvent(eventProperties);

            //Assert
            eventProperties["prop"].Should().Be("value");
        }

        [Test]
        public void KV_FILTER_SHOULD_PARSE_DEFAULT_SPLITS()
        {
            var filter = new KvFilter();
            filter.PrepareConfiguration(null);
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "k1=v1 k2:v2,k3=v3" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties["k1"].Should().Be("v1");
            eventProperties["k2"].Should().Be("v2");
            eventProperties["k3"].Should().Be("v3");
        }

        [Test]
        public void KV_FILTER_SHOULD_PARSE_CUSTOM_FIELD_AND_VALUE_SPLITS()
        {
            var filter = new KvFilter
            {
                SourceKey = "Payload",
                FieldSplit = ";",
                ValueSplit = "|"
            };
            filter.PrepareConfiguration(null);
            var eventProperties = new Dictionary<string, object>
            {
                { "Payload", "env|prod;region|us-east" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties["env"].Should().Be("prod");
            eventProperties["region"].Should().Be("us-east");
        }

        [Test]
        public void KV_FILTER_SHOULD_PARSE_QUOTED_BRACKETED_AND_PARENTHESIZED_VALUES()
        {
            var filter = new KvFilter();
            filter.PrepareConfiguration(null);
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "dq=\"hello world\" sq='single value' br=[a b c] pr=(x y z)" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties["dq"].Should().Be("hello world");
            eventProperties["sq"].Should().Be("single value");
            eventProperties["br"].Should().Be("a b c");
            eventProperties["pr"].Should().Be("x y z");
        }

        [Test]
        public void KV_FILTER_SHOULD_TRIM_KEYS_AND_VALUES()
        {
            var filter = new KvFilter
            {
                TrimKey = "_",
                TrimValue = "*"
            };
            filter.PrepareConfiguration(null);
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "_user_=*alice* __role__=**admin**" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties["user"].Should().Be("alice");
            eventProperties["role"].Should().Be("admin");
        }

        [Test]
        public void KV_FILTER_RECURSIVE_SHOULD_NEST_KV_PAIRS_AND_KEEP_NON_KV_LEAVES()
        {
            var filter = new KvFilter { Recursive = true };
            filter.PrepareConfiguration(null);
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "outer=[inner1=val1 inner2=val2] leaf=\"plain text\"" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties["leaf"].Should().Be("plain text");
            eventProperties["outer"].Should().BeOfType<Dictionary<string, object>>();
            var nested = (Dictionary<string, object>)eventProperties["outer"];
            nested["inner1"].Should().Be("val1");
            nested["inner2"].Should().Be("val2");
        }

        [Test]
        public void KV_FILTER_SHOULD_IGNORE_MISSING_OR_NON_STRING_SOURCE_KEY()
        {
            var filter = new KvFilter { SourceKey = "Message" };
            filter.PrepareConfiguration(null);

            var missingEvent = new Dictionary<string, object> { { "Other", "a=1" } };
            filter.PrepareEvent(missingEvent);
            missingEvent.Should().NotContainKey("a");

            var nonStringEvent = new Dictionary<string, object> { { "Message", 12345 } };
            filter.PrepareEvent(nonStringEvent);
            nonStringEvent.Count.Should().Be(1);
            nonStringEvent["Message"].Should().Be(12345);
        }

        [Test]
        public void GROK_FILTER_SHOULD_CAPTURE_BUILT_IN_WORD_INT_AND_UUID_PATTERNS()
        {
            var filter = new GrokFilter
            {
                Pattern = "%{WORD:action} %{INT:code} %{UUID:requestId}"
            };
            filter.PrepareConfiguration(null);

            const string uuid = "550e8400-e29b-41d4-a716-446655440000";
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "LOGIN 200 " + uuid }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties["action"].Should().Be("LOGIN");
            eventProperties["code"].Should().Be("200");
            eventProperties["requestId"].Should().Be(uuid);
            eventProperties.Should().NotContainKey(LoggingEventExtensions.TagsKeyName);
        }

        [Test]
        public void GROK_FILTER_OVERWRITE_TRUE_SHOULD_REPLACE_EXISTING_VALUE()
        {
            var filter = new GrokFilter
            {
                Pattern = "%{WORD:status}",
                Overwrite = true
            };
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "OK" },
                { "status", "PENDING" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties["status"].Should().Be("OK");
        }

        [Test]
        public void GROK_FILTER_OVERWRITE_FALSE_SHOULD_APPEND_TO_EXISTING_VALUE()
        {
            var filter = new GrokFilter
            {
                Pattern = "%{WORD:status}",
                Overwrite = false
            };
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "OK" },
                { "status", "PENDING" }
            };

            filter.PrepareEvent(eventProperties);

            ((IEnumerable<object>)eventProperties["status"]).Should().BeEquivalentTo(new object[] { "PENDING", "OK" });
        }

        [Test]
        public void GROK_FILTER_SHOULD_ADD_FAILED_TAG_ON_MISMATCH()
        {
            var filter = new GrokFilter
            {
                Pattern = "^%{INT:code}$"
            };
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "not-an-int" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties.Should().ContainKey(LoggingEventExtensions.TagsKeyName);
            eventProperties[LoggingEventExtensions.TagsKeyName].Should().Be("GrokMatchFailed");
        }

        [Test]
        public void GROK_FILTER_SHOULD_IGNORE_MISSING_SOURCE_KEY()
        {
            var filter = new GrokFilter
            {
                SourceKey = "CustomMessage",
                Pattern = "%{WORD:action}"
            };
            var eventProperties = new Dictionary<string, object>
            {
                { "Message", "LOGIN" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties.Should().NotContainKey("action");
            eventProperties.Should().NotContainKey(LoggingEventExtensions.TagsKeyName);
        }

        [Test]
        public void GROK_FILTER_PATTERN_GETTER_RETURNS_EMPTY_BEFORE_SET_AND_REGEX_AFTER_SET()
        {
            var filter = new GrokFilter();

            filter.Pattern.Should().BeEmpty();

            filter.Pattern = "%{INT:num}";

            filter.Pattern.Should().NotBeNullOrEmpty();
            filter.Pattern.Should().Contain("(?<num>");
        }

        [Test]
        public void XML_FILTER_SHOULD_PARSE_NESTED_XML_WHEN_FLATTEN_DISABLED()
        {
            var filter = new XmlFilter { SourceKey = "XmlRaw", FlattenXml = false };
            filter.PrepareConfiguration(null);
            var eventProperties = new Dictionary<string, object>
            {
                { "XmlRaw", "<root><child>hello</child></root>" }
            };

            filter.PrepareEvent(eventProperties);

            eventProperties["XmlRaw"].Should().BeAssignableTo<JToken>();
            ((JToken)eventProperties["XmlRaw"])["root"]["child"].Value<string>().Should().Be("hello");
        }

        [Test]
        public void XML_FILTER_SHOULD_FLATTEN_XML_WITH_DEFAULT_AND_CUSTOM_SEPARATOR()
        {
            var defaultFilter = new XmlFilter { SourceKey = "XmlRaw", FlattenXml = true };
            defaultFilter.PrepareConfiguration(null);
            var defaultEvent = new Dictionary<string, object>
            {
                { "XmlRaw", "<root><child>hello</child></root>" }
            };

            defaultFilter.PrepareEvent(defaultEvent);
            defaultEvent["root_child"].Should().Be("hello");

            var customFilter = new XmlFilter { SourceKey = "XmlRaw", FlattenXml = true, Separator = "." };
            customFilter.PrepareConfiguration(null);
            var customEvent = new Dictionary<string, object>
            {
                { "XmlRaw", "<root><child>world</child></root>" }
            };

            customFilter.PrepareEvent(customEvent);
            customEvent["root.child"].Should().Be("world");
        }

        [Test]
        public void XML_FILTER_SHOULD_SUPPORT_SMART_FORMATTED_SOURCE_KEY_AND_IGNORE_MISSING_KEY()
        {
            var filter = new XmlFilter { SourceKey = "%{TargetKey}", FlattenXml = true };
            filter.PrepareConfiguration(null);

            var eventProperties = new Dictionary<string, object>
            {
                { "TargetKey", "Payload" },
                { "Payload", "<item><name>widget</name></item>" }
            };
            filter.PrepareEvent(eventProperties);
            eventProperties["item_name"].Should().Be("widget");

            var missingEvent = new Dictionary<string, object>
            {
                { "TargetKey", "NonExistent" }
            };
            filter.PrepareEvent(missingEvent);
            missingEvent.Count.Should().Be(1);
        }

        [Test]
        public void ELASTIC_APPENDER_FILTERS_VALIDATE_THROWS_ON_EMPTY_OR_NULL_REQUIRED_PROPERTIES()
        {
            var invalidKv = new KvFilter { FieldSplit = "" };
            Action actKv = () => ElasticAppenderFilters.ValidateFilterProperties(invalidKv);
            actKv.Should().Throw<InvalidFilterConfigurationException>()
                .WithMessage("*FieldSplit*KvFilter*");

            var invalidGrok = new GrokFilter();
            Action actGrok = () => ElasticAppenderFilters.ValidateFilterProperties(invalidGrok);
            actGrok.Should().Throw<InvalidFilterConfigurationException>()
                .WithMessage("*Pattern*GrokFilter*");

            var nullSourceKv = new KvFilter { SourceKey = null };
            Action actNull = () => ElasticAppenderFilters.ValidateFilterProperties(nullSourceKv);
            actNull.Should().Throw<InvalidFilterConfigurationException>()
                .WithMessage("*SourceKey*KvFilter*");
        }

        [Test]
        public void ELASTIC_APPENDER_FILTERS_PREPARE_CONFIGURATION_AND_EVENT_EXECUTE_IN_ORDER()
        {
            var filters = new ElasticAppenderFilters();
            var client = Substitute.For<IElasticsearchClient>();

            filters.AddAdd(new AddValueFilter { Key = "step", Value = "initial", Overwrite = true });
            filters.AddRename(new RenameKeyFilter { Key = "step", RenameTo = "renamedStep", Overwrite = true });
            var convert = new ConvertFilter();
            convert.AddToUpper("renamedStep");
            filters.AddConvert(convert);

            filters.PrepareConfiguration(client);

            var eventProperties = new Dictionary<string, object>();
            filters.PrepareEvent(eventProperties);

            eventProperties.Should().NotContainKey("step");
            eventProperties["renamedStep"].Should().Be("INITIAL");
        }

        [Test]
        public void ELASTIC_APPENDER_FILTERS_ALL_ADD_HELPER_METHODS_REGISTER_FILTERS()
        {
            var filters = new ElasticAppenderFilters();
            var client = Substitute.For<IElasticsearchClient>();

            filters.AddAdd(new AddValueFilter { Key = "added", Value = "yes", Overwrite = true });
            filters.AddRemove(new RemoveKeyFilter { Key = "toRemove" });
            filters.AddRename(new RenameKeyFilter { Key = "oldName", RenameTo = "newName", Overwrite = true });
            filters.AddKv(new KvFilter { SourceKey = "kvInput" });
            filters.AddGrok(new GrokFilter { SourceKey = "grokInput", Pattern = "%{WORD:grokWord}" });
            filters.AddConvertToArray(new ConvertToArrayFilter { SourceKey = "csvInput", Seperators = "," });
            filters.AddJson(new JsonFilter { SourceKey = "jsonInput", FlattenJson = true });
            filters.AddXml(new XmlFilter { SourceKey = "xmlInput", FlattenXml = true });
            var convert = new ConvertFilter();
            convert.AddToLower("upperInput");
            filters.AddConvert(convert);

            filters.PrepareConfiguration(client);

            var eventProperties = new Dictionary<string, object>
            {
                { "toRemove", "bye" },
                { "oldName", "moved" },
                { "kvInput", "kvKey=kvVal" },
                { "grokInput", "hello" },
                { "csvInput", "a,b" },
                { "jsonInput", "{\"jKey\":\"jVal\"}" },
                { "xmlInput", "<x><k>xVal</k></x>" },
                { "upperInput", "LOUD" }
            };

            filters.PrepareEvent(eventProperties);

            eventProperties["added"].Should().Be("yes");
            eventProperties.Should().NotContainKey("toRemove");
            eventProperties.Should().NotContainKey("oldName");
            eventProperties["newName"].Should().Be("moved");
            eventProperties["kvKey"].Should().Be("kvVal");
            eventProperties["grokWord"].Should().Be("hello");
            eventProperties["csvInput"].Should().BeEquivalentTo(new[] { "a", "b" });
            eventProperties["jKey"].Should().Be("jVal");
            eventProperties["x_k"].Should().Be("xVal");
            eventProperties["upperInput"].Should().Be("loud");
        }

        private class MockEventObject
        {
            private readonly string _value;

            public MockEventObject(string value)
            {
                _value = value;
            }

            public override string ToString()
            {
                return _value;
            }
        }
    }
}