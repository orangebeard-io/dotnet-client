using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Orangebeard.Client.V3;
using Orangebeard.Client.V3.ClientUtils;
using Orangebeard.Client.V3.Entity;
using Orangebeard.Client.V3.Entity.Suite;
using Orangebeard.Client.V3.Entity.Test;
using Orangebeard.Client.V3.Entity.TestRun;
using Xunit;

namespace Orangebeard.Client.Tests
{
    /// <summary>Reporting to an Orangebeard that cannot be reached must end soon, and not keep the tests waiting.</summary>
    [Collection("RunInfoFile")] // ORANGEBEARD_RUN_INFO_FILE applies to the whole process
    public class UnreachableOrangebeardTests : IDisposable
    {
        private readonly TcpListener _server = new TcpListener(IPAddress.Loopback, 0);
        private readonly List<string> _requests = new List<string>();
        private readonly List<TcpClient> _connections = new List<TcpClient>();
        private readonly string _url;

        /// <summary>The complete HTTP answer to a request ("POST /..."), or null to never answer.</summary>
        private volatile Func<string, string> _answer = Answer;

        public UnreachableOrangebeardTests()
        {
            _server.Start();
            _url = $"http://127.0.0.1:{((IPEndPoint)_server.LocalEndpoint).Port}";
            Task.Run(async () =>
            {
                while (true)
                {
                    var connection = await _server.AcceptTcpClientAsync();
                    lock (_connections) _connections.Add(connection);
                    _ = Task.Run(() => Serve(connection));
                }
            });
        }

        public void Dispose()
        {
            _server.Stop();
            lock (_connections) _connections.ForEach(c => c.Dispose());
        }

        private async Task Serve(TcpClient connection)
        {
            var stream = connection.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            var request = await reader.ReadLineAsync();
            if (request == null) return;
            var length = 0;
            string header;
            while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync()))
            {
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(header.Substring(15));
            }

            var body = new char[length];
            await reader.ReadBlockAsync(body, 0, length);
            lock (_requests) _requests.Add(request);
            var answer = _answer(request);
            if (answer == null) return;
            var bytes = Encoding.ASCII.GetBytes(answer);
            await stream.WriteAsync(bytes, 0, bytes.Length);
            if (answer.Contains("Connection: close")) connection.Dispose();
        }

        private static string Http(int status, string body) =>
            $"HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";

        private static string Answer(string request)
        {
            if (request.StartsWith("PUT")) return Http(200, "");
            return request.Contains("/suite/start")
                ? Http(201, "[{\"suiteUUID\":\"" + Guid.NewGuid() + "\"}]")
                : Http(201, "\"" + Guid.NewGuid() + "\"");
        }

        private int Count(string part)
        {
            lock (_requests) return _requests.Count(r => r.Contains(part));
        }

        /// <summary>Waits 300 ms for an answer; tries 5 times, 10 ms after the first failure and twice as long each time.</summary>
        private static OrangebeardAsyncV3Client Client(string url) => new OrangebeardAsyncV3Client(
            new OrangebeardV3Client(url, "token", "project", true, null,
                new RetrySettings(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(10))));

        private static Guid StartRun(OrangebeardAsyncV3Client client) =>
            client.StartTestRun(new StartTestRun { TestSetName = "set", StartTime = DateTime.UtcNow });

        private static Guid StartSuite(OrangebeardAsyncV3Client client, Guid run) =>
            client.StartSuite(new StartSuite { TestRunUUID = run, SuiteNames = new List<string> { "suite" } })[0];

        private static Guid StartTest(OrangebeardAsyncV3Client client, Guid run, Guid suite, string name) =>
            client.StartTest(new StartTest
                { TestRunUUID = run, SuiteUUID = suite, TestName = name, TestType = TestType.TEST, StartTime = DateTime.UtcNow });

        private static FinishTestRunResult Finish(OrangebeardAsyncV3Client client, Guid run) =>
            client.FinishTestRunWithResult(run, new FinishTestRun());

        /// <summary>Everything a listener does for one test. Returns how long finishing took.</summary>
        private static TimeSpan ReportOneTest(OrangebeardAsyncV3Client client, out FinishTestRunResult result)
        {
            var run = StartRun(client);
            var test = StartTest(client, run, StartSuite(client, run), "t");
            client.FinishTest(test, new FinishTest { TestRunUUID = run, Status = TestStatus.PASSED, EndTime = DateTime.UtcNow });
            var watch = Stopwatch.StartNew();
            result = Finish(client, run);
            return watch.Elapsed;
        }

        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(15);

        [Fact]
        public void ARefusedConnectionDoesNotHoldUpTheEnd()
        {
            _server.Stop();

            Assert.True(ReportOneTest(Client(_url), out var result) < Soon);
            Assert.Equal(FinishTestRunStatus.NotStarted, result.Status);
        }

        [Fact]
        public void AStartThatIsNotAnsweredIsNotSentAgain()
        {
            _answer = _ => null;

            Assert.True(ReportOneTest(Client(_url), out var result) < Soon);
            Assert.Equal(FinishTestRunStatus.NotStarted, result.Status);
            // Orangebeard may have started a run without telling, a second request would start another one
            Assert.Equal(1, Count("/test-run/start"));
            Assert.Equal(1, Count(""));
        }

        [Fact]
        public void AnAnswerThatBreaksOffHalfwayDoesNotHoldUpTheEnd()
        {
            _answer = _ => "HTTP/1.1 201 X\r\nContent-Length: 38\r\n\r\n\"";

            Assert.True(ReportOneTest(Client(_url), out _) < Soon);
        }

        [Fact]
        public void AFailedSuiteDoesNotHoldUpTheEnd()
        {
            _answer = request => request.Contains("/suite/start") ? Http(400, "") : Answer(request);

            Assert.True(ReportOneTest(Client(_url), out _) < Soon);
            Assert.Equal(1, Count("/test-run/finish/"));
        }

        [Fact]
        public void ReportingStopsWhenOrangebeardDoesNotAnswerAnymore()
        {
            var client = Client(_url);
            var run = StartRun(client);
            var suite = StartSuite(client, run);
            Assert.True(SpinWait.SpinUntil(() => Count("/suite/start") == 1, Soon));
            _answer = _ => null;
            for (var i = 0; i < 1000; i++) StartTest(client, run, suite, "t" + i);

            var watch = Stopwatch.StartNew();
            Finish(client, run);

            Assert.True(watch.Elapsed < Soon, $"took {watch.Elapsed}");
            Assert.True(Count("/test/start") < 500, $"{Count("/test/start")} requests");
        }

        [Fact]
        public void ReportingGoesOnAfterAShortOutage()
        {
            var tests = 0;
            _answer = request => request.Contains("/test/start") && Interlocked.Increment(ref tests) <= 40 ? Http(503, "") : Answer(request);
            var client = Client(_url);
            var run = StartRun(client);
            var suite = StartSuite(client, run);
            for (var i = 0; i < 20; i++) StartTest(client, run, suite, "t" + i);

            Finish(client, run);

            Assert.Equal(60, Count("/test/start")); // 40 failed, 20 succeeded
            Assert.Equal(1, Count("/test-run/finish/"));
        }

        [Fact]
        public void AFinishThatIsNotAnsweredIsSentAgain()
        {
            var finishes = 0;
            _answer = request => request.Contains("/test-run/finish/") && Interlocked.Increment(ref finishes) == 1 ? null : Answer(request);
            var client = Client(_url);

            Finish(client, StartRun(client));

            Assert.Equal(2, finishes);
        }
    }
}
