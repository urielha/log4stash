using System;
using System.Threading;

namespace log4stash.Timing
{
    public class IndexingTimer : IIndexingTimer
    {
        private readonly Timer _timer;
        private int _disposed;

        public event EventHandler Elapsed;
        public int WaitTimeout { get; set; }

        public IndexingTimer(int timeout)
        {
            _timer = new Timer((state => ElapsedAction()), null, timeout, timeout);
        }

        public void ElapsedAction()
        {
            if (Elapsed != null)
            {
                Elapsed.Invoke(this, null);
            }
        }

        public void Restart(int timeout)
        {
            var timespan = TimeSpan.FromMilliseconds(timeout);
            _timer.Change(timespan, timespan);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            var waitTimeout = WaitTimeout < Timeout.Infinite ? 0 : WaitTimeout;
            var notifyObj = new AutoResetEvent(false);
            if (!_timer.Dispose(notifyObj))
            {
                notifyObj.Dispose();
                return;
            }

            if (notifyObj.WaitOne(waitTimeout))
            {
                notifyObj.Dispose();
            }
        }
    }
}
