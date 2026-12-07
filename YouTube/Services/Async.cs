using System;
using System.Threading;
using System.Windows.Threading;

namespace YouTube
{
    /// <summary>
    /// Background work for .NET 3.5 (no Task): runs on the thread pool, then reports back
    /// on the dispatcher of the thread that started it (the UI thread).
    /// </summary>
    public static class Async
    {
        public static void Run<T>(Func<T> work, Action<T> done, Action<Exception> fail)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;

            ThreadPool.QueueUserWorkItem(delegate
            {
                T result;

                try
                {
                    result = work();
                }
                catch (Exception ex)
                {
                    if (fail != null)
                        dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate { fail(ex); });
                    return;
                }

                if (done != null)
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate { done(result); });
            });
        }

        public static void Run(Action work, Action done, Action<Exception> fail)
        {
            Run<object>(delegate { work(); return null; }, done == null ? null : (Action<object>)delegate { done(); }, fail);
        }
    }

    /// <summary>
    /// Identifies the latest of a series of requests (e.g. feed loads), so results of earlier,
    /// replaced requests can be dropped when they arrive late.
    /// </summary>
    public class RequestCounter
    {
        private int current;

        /// <summary>
        /// Starts a new request, replacing the previous one; returns its id
        /// </summary>
        public int Next()
        {
            return ++current;
        }

        /// <summary>
        /// Drops the current request, so its result is ignored
        /// </summary>
        public void Cancel()
        {
            current++;
        }

        public bool IsCurrent(int id)
        {
            return id == current;
        }
    }
}
