using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;

namespace DynamicsCrm.DevKit2019.UnitTests.TestInfrastructure
{
    internal static class StaRunner
    {
        private sealed class WorkItem
        {
            public Action Action;
            public ManualResetEventSlim Done;
            public ExceptionDispatchInfo Error;
        }

        private static readonly BlockingCollection<WorkItem> Queue = new BlockingCollection<WorkItem>();
        private static readonly Thread WorkerThread = CreateWorkerThread();

        private static Thread CreateWorkerThread()
        {
            var thread = new Thread(WorkerLoop)
            {
                Name = "DevKit2019.StaRunner",
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return thread;
        }

        private static void WorkerLoop()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            foreach (var item in Queue.GetConsumingEnumerable())
            {
                try
                {
                    item.Action();
                    dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                }
                catch (Exception ex)
                {
                    item.Error = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    item.Done.Set();
                }
            }
        }

        public static void Run(Action action)
        {
            if (Thread.CurrentThread == WorkerThread)
            {
                action();
                return;
            }

            using (var done = new ManualResetEventSlim(false))
            {
                var item = new WorkItem { Action = action, Done = done };
                Queue.Add(item);
                done.Wait();
                item.Error?.Throw();
            }
        }
    }
}
