using System;
using FluentAssertions;
using log4stash.LogEvent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace log4stash.UnitTests
{
    [TestFixture]
    public class JsonSerializableExceptionTests
    {
        private BasicJsonSerializableExceptionFactory _factory;

        [SetUp]
        public void Setup()
        {
            _factory = new BasicJsonSerializableExceptionFactory();
        }

        [Test]
        public void Create_WhenExceptionIsNull_ReturnsNull()
        {
            var result = _factory.Create(null);

            result.Should().BeNull();
        }

        [Test]
        public void Create_SimpleException_PopulatesBasicPropertiesAndData()
        {
            var ex = new InvalidOperationException("Something went wrong")
            {
                HelpLink = "https://example.com/help",
                Source = "TestSource"
            };
            ex.Data["Key1"] = "Value1";
            ex.Data["Count"] = 42;

            var result = _factory.Create(ex);

            result.Should().NotBeNull();
            result.Type.Should().Be(typeof(InvalidOperationException).FullName);
            result.Message.Should().Be("Something went wrong");
            result.HResult.Should().Be(ex.HResult);
            result.HelpLink.Should().Be("https://example.com/help");
            result.Source.Should().Be("TestSource");
            result.Data.Should().BeSameAs(ex.Data);
            result.Data["Key1"].Should().Be("Value1");
            result.Data["Count"].Should().Be(42);
            result.StackTrace.Should().BeNull();
            result.TargetSite.Should().BeNull();
            result.InnerException.Should().BeNull();
        }

        [Test]
        public void Create_ThrownException_PopulatesStackTraceAndTargetSite()
        {
            Exception caught = null;
            try
            {
                ThrowSampleException();
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            var result = _factory.Create(caught);

            result.Should().NotBeNull();
            result.StackTrace.Should().NotBeNullOrEmpty();
            result.StackTrace.Should().Contain(nameof(ThrowSampleException));
            result.TargetSite.Should().NotBeNullOrEmpty();
            result.TargetSite.Should().Contain(nameof(ThrowSampleException));
        }

        [Test]
        public void Create_NestedInnerExceptions_ConvertsRecursively()
        {
            var root = new ArgumentException("Root cause");
            var middle = new InvalidOperationException("Middle failure", root);
            var outer = new ApplicationException("Outer failure", middle);

            var result = _factory.Create(outer);

            result.Type.Should().Be(typeof(ApplicationException).FullName);
            result.Message.Should().Be("Outer failure");
            result.InnerException.Should().NotBeNull();
            result.InnerException.Type.Should().Be(typeof(InvalidOperationException).FullName);
            result.InnerException.Message.Should().Be("Middle failure");
            result.InnerException.InnerException.Should().NotBeNull();
            result.InnerException.InnerException.Type.Should().Be(typeof(ArgumentException).FullName);
            result.InnerException.InnerException.Message.Should().Be("Root cause");
            result.InnerException.InnerException.InnerException.Should().BeNull();
        }

        [Test]
        public void Create_SerializesCleanlyWithNewtonsoftJson()
        {
            var inner = new ArgumentNullException("param", "Missing param");
            var outer = new InvalidOperationException("Outer error", inner)
            {
                Source = "UnitTests"
            };
            outer.Data["RequestId"] = "req-123";

            var serializable = _factory.Create(outer);
            var json = JsonConvert.SerializeObject(serializable);

            var parsed = JObject.Parse(json);
            parsed["Type"].Value<string>().Should().Be(typeof(InvalidOperationException).FullName);
            parsed["Message"].Value<string>().Should().Be("Outer error");
            parsed["Source"].Value<string>().Should().Be("UnitTests");
            parsed["Data"]["RequestId"].Value<string>().Should().Be("req-123");
            parsed["InnerException"]["Type"].Value<string>().Should().Be(typeof(ArgumentNullException).FullName);
        }

        private static void ThrowSampleException()
        {
            throw new InvalidOperationException("Thrown from helper");
        }
    }
}
