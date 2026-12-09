using System;

namespace log4stash.Timing
{
    public interface IIndexingTimer : IDisposable
    {
        event EventHandler Elapsed;
        int WaitTimeout { get; set; }
        void ElapsedAction();
        void Restart(int timeout);
    }
}