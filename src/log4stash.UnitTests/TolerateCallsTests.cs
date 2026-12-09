using System;
using System.Threading;
using System.Threading.Tasks;
using log4stash.Extensions;
using NUnit.Framework;

namespace log4stash.UnitTests
{
    class FuncMock
    {
        private int _times;

        public int Times
        {
            get { return _times; }
            set { _times = value; }
        }

        public void Inc()
        {
            Interlocked.Increment(ref _times);
        }
    }

    [TestFixture]
    public class TolerateCallsTests
    {
        private const int TimeSec = 1;
        private void Checker(TolerateCallsBase tolerator, bool shouldTolerate)
        {
            var t = GetType();
            var mock = new FuncMock();

            Parallel.For(0, 100, i => tolerator.Call(mock.Inc, t, 0));
            Assert.That(mock.Times, Is.EqualTo(shouldTolerate ? 1 : 100));

            Parallel.For(0, 100, i => tolerator.Call(mock.Inc, t, 1));
            Assert.That(mock.Times, Is.EqualTo(shouldTolerate ? 2 : 200));

            Thread.Sleep(TimeSpan.FromSeconds(TimeSec));

            Parallel.For(0, 100, i => tolerator.Call(mock.Inc, t, 0));
            Parallel.For(0, 100, i => tolerator.Call(mock.Inc, t, 1));

            Assert.That(mock.Times, Is.EqualTo(shouldTolerate ? 4 : 400));
        }

        [Test]
        public void CheckTolerance()
        {
            Checker(new TolerateCalls(TimeSpan.FromSeconds(TimeSec)), true);
        }

        [Test]
        public void Factory()
        {
            var factory = new TolerateCallsFactory();
            Checker(factory.Create(0), false);
            Checker(factory.Create(-1), false);
            Checker(factory.Create(TimeSec), true);
        }
    }
}