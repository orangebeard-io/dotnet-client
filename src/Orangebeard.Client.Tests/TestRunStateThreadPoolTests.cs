using System;
using System.Threading;
using Orangebeard.Client.V3;
using Xunit;

namespace Orangebeard.Client.Tests
{
    /// <summary>Occupies the whole thread pool, so these tests cannot run next to others.</summary>
    [CollectionDefinition("Thread pool", DisableParallelization = true)]
    public class ThreadPoolCollection
    {
    }

    [Collection("Thread pool")]
    public class TestRunStateThreadPoolTests
    {
        [Fact]
        public void TheDeadlineAlsoHoldsWhenAllWorkerThreadsAreBusy()
        {
            var client = new OrangebeardAsyncV3Client("http://127.0.0.1:1", "token", "project", true);
            using (var release = new ManualResetEvent(false))
            using (var released = new CountdownEvent(500))
            {
                for (var i = 0; i < released.InitialCount; i++)
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        release.WaitOne();
                        released.Signal();
                    });
                }

                var answered = false;
                var caller = new Thread(() =>
                {
                    client.GetTestRunState(Guid.NewGuid(), TimeSpan.FromMilliseconds(300));
                    answered = true;
                });
                caller.Start();
                caller.Join(3000);
                var inTime = answered;

                release.Set();
                released.Wait();
                caller.Join();
                Assert.True(inTime);
            }
        }
    }
}
