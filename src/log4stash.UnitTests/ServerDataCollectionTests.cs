using System;
using System.Collections;
using System.Collections.Generic;
using FluentAssertions;
using log4stash.Configuration;
using NUnit.Framework;

namespace log4stash.UnitTests
{
    [TestFixture]
    public class ServerDataCollectionTests
    {
        [Test]
        public void ServerData_Properties_StoreAssignedValues()
        {
            var server = new ServerData
            {
                Address = "elastic.local",
                Port = 9200,
                Path = "/es"
            };

            server.Address.Should().Be("elastic.local");
            server.Port.Should().Be(9200);
            server.Path.Should().Be("/es");
        }

        [Test]
        public void AddServer_And_AddServerData_AddItemsToCollection()
        {
            var collection = new ServerDataCollection();
            var server1 = new ServerData { Address = "host1", Port = 9200, Path = "/a" };
            IServerData server2 = new ServerData { Address = "host2", Port = 9201, Path = "/b" };

            collection.AddServer(server1);
            collection.AddServerData(server2);

            collection.Count.Should().Be(2);
            collection[0].Should().BeSameAs(server1);
            collection[1].Should().BeSameAs(server2);
        }

        [Test]
        public void GetRandomServerData_SingleServer_ReturnsThatServer()
        {
            var server = new ServerData { Address = "only-host", Port = 9200 };
            var collection = new ServerDataCollection { server };

            collection.GetRandomServerData().Should().BeSameAs(server);
        }

        [Test]
        public void GetRandomServerData_MultipleServers_ReturnsServerFromCollection()
        {
            var server1 = new ServerData { Address = "host1", Port = 9201 };
            var server2 = new ServerData { Address = "host2", Port = 9202 };
            var server3 = new ServerData { Address = "host3", Port = 9203 };
            var collection = new ServerDataCollection { server1, server2, server3 };

            var selected = collection.GetRandomServerData();

            collection.Should().Contain(selected);
        }

        [Test]
        public void GetRandomServerData_EmptyCollection_ThrowsInvalidOperationException()
        {
            var collection = new ServerDataCollection();

            Action act = () => collection.GetRandomServerData();

            act.Should().Throw<InvalidOperationException>();
        }

        [Test]
        public void IListMembers_AddCountContainsIndexOfInsertRemoveRemoveAtIndexerClear_WorkAsExpected()
        {
            var collection = new ServerDataCollection();
            var s1 = new ServerData { Address = "host1", Port = 9201 };
            var s2 = new ServerData { Address = "host2", Port = 9202 };
            var s3 = new ServerData { Address = "host3", Port = 9203 };
            var s4 = new ServerData { Address = "host4", Port = 9204 };

            collection.IsReadOnly.Should().BeFalse();
            collection.Count.Should().Be(0);

            collection.Add(s1);
            collection.Add(s3);
            collection.Count.Should().Be(2);
            collection.Contains(s1).Should().BeTrue();
            collection.Contains(s2).Should().BeFalse();
            collection.IndexOf(s3).Should().Be(1);
            collection.IndexOf(s2).Should().Be(-1);

            collection.Insert(1, s2);
            collection.Count.Should().Be(3);
            collection[1].Should().BeSameAs(s2);

            collection[1] = s4;
            collection[1].Should().BeSameAs(s4);
            collection.Contains(s2).Should().BeFalse();

            collection.Remove(s2).Should().BeFalse();
            collection.Remove(s4).Should().BeTrue();
            collection.Count.Should().Be(2);

            collection.RemoveAt(0);
            collection.Count.Should().Be(1);
            collection[0].Should().BeSameAs(s3);

            collection.Clear();
            collection.Count.Should().Be(0);
        }

        [Test]
        public void CopyTo_CopiesElementsAtSpecifiedIndex()
        {
            var s1 = new ServerData { Address = "host1", Port = 9201 };
            var s2 = new ServerData { Address = "host2", Port = 9202 };
            var collection = new ServerDataCollection { s1, s2 };
            var target = new IServerData[3];

            collection.CopyTo(target, 1);

            target[0].Should().BeNull();
            target[1].Should().BeSameAs(s1);
            target[2].Should().BeSameAs(s2);
        }

        [Test]
        public void GetEnumerator_GenericAndNonGeneric_EnumerateAllItems()
        {
            var s1 = new ServerData { Address = "host1", Port = 9201 };
            var s2 = new ServerData { Address = "host2", Port = 9202 };
            var collection = new ServerDataCollection { s1, s2 };

            var genericItems = new List<IServerData>();
            using (var enumerator = collection.GetEnumerator())
            {
                while (enumerator.MoveNext())
                {
                    genericItems.Add(enumerator.Current);
                }
            }

            var nonGenericItems = new List<object>();
            var nonGenericEnumerator = ((IEnumerable)collection).GetEnumerator();
            while (nonGenericEnumerator.MoveNext())
            {
                nonGenericItems.Add(nonGenericEnumerator.Current);
            }

            genericItems.Should().Equal(s1, s2);
            nonGenericItems.Should().Equal(s1, s2);
        }
    }
}
