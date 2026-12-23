using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Orangebeard.Client.V3;
using Orangebeard.Client.V3.Entity.TestRun;
using Xunit;

namespace Orangebeard.Client.Tests
{
    public class TestRunStateTests : IDisposable
    {
        private const string Token = "obp_personalToken_123-abc";
        private static readonly Guid Run = Guid.NewGuid();
        private static readonly TimeSpan Ample = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan NoDelay = TimeSpan.FromMilliseconds(1);

        private readonly HttpListener _server = new HttpListener();
        private readonly string _url;
        private readonly ConcurrentQueue<string> _requests = new ConcurrentQueue<string>();
        private volatile int _failures;
        private volatile int _status = 200;
        private volatile string _body = "";
        private volatile int _delay;
        private volatile int _answered;

        public TestRunStateTests()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _url = $"http://localhost:{port}/acme";
            _server.Prefixes.Add($"http://localhost:{port}/");
            _server.Start();
            Task.Run(Serve);
        }

        public void Dispose()
        {
            _server.Close();
        }

        private async Task Serve()
        {
            while (_server.IsListening)
            {
                try
                {
                    var context = await _server.GetContextAsync();
                    _requests.Enqueue(context.Request.HttpMethod + " " + context.Request.Url.AbsolutePath + " " +
                                      context.Request.Headers["Authorization"]);
                    if (_delay > 0) await Task.Delay(_delay);
                    var isStart = context.Request.Url.AbsolutePath.EndsWith("/test-run/start");
                    context.Response.StatusCode = isStart ? 201 : _requests.Count <= _failures ? 503 : _status;
                    context.Response.ContentType = "application/json";
                    var body = Encoding.UTF8.GetBytes(isStart ? "\"" + Guid.NewGuid() + "\"" : _body);
                    context.Response.OutputStream.Write(body, 0, body.Length);
                    context.Response.Close();
                    _answered++;
                }
                catch (Exception)
                {
                    // the server was closed, or the client gave up
                }
            }
        }

        private OrangebeardV3Client Client(string url = null) =>
            new OrangebeardV3Client(url ?? _url, Token, "project", true);

        [Theory]
        [InlineData("RUNNING", TestRunState.Running)]
        [InlineData("FINISHED", TestRunState.Finished)]
        [InlineData("PROCESSED", TestRunState.Processed)]
        [InlineData("UNKNOWN", TestRunState.Unknown)]
        public void EveryStateIsUnderstood(string state, TestRunState expected)
        {
            _body = "{\"state\":\"" + state + "\",\"extra\":1}";

            Assert.Equal(expected, new OrangebeardAsyncV3Client(_url, Token, "project", true).GetTestRunState(Run));
            Assert.Equal(new[] { $"GET /acme/listener/v3/project/test-run/state/{Run} Bearer {Token}" }, _requests);
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"state\":\"SOMETHING_NEW\"}")]
        [InlineData("{\"state\":1}")]
        [InlineData("{}")]
        [InlineData("null")]
        [InlineData("[1,2")]
        [InlineData("<html>gateway</html>")]
        public async Task AnUnusableAnswerIsNull(string body)
        {
            _body = body;

            Assert.Null(await Client().GetTestRunState(Run, Ample, NoDelay));
        }

        [Theory]
        [InlineData(401)]
        [InlineData(403)]
        [InlineData(404)]
        public async Task AnOlderServerOrMissingAccessIsNullWithoutRetryingAndReportingGoesOn(int status)
        {
            _status = status;
            var client = Client();

            Assert.Null(await client.GetTestRunState(Run, Ample, NoDelay));
            Assert.Single(_requests);
            Assert.NotNull(await client.StartTestRun(new StartTestRun { TestSetName = "set" }));
        }

        [Fact]
        public async Task AServerErrorIsRetried()
        {
            _failures = 2;
            _body = "{\"state\":\"RUNNING\"}";

            Assert.Equal(TestRunState.Running, await Client().GetTestRunState(Run, Ample, NoDelay));
            Assert.Equal(3, _requests.Count);
        }

        [Fact]
        public async Task ASlowAnswerIsGivenUpAtTheDeadline()
        {
            _body = "{\"state\":\"RUNNING\"}";
            _delay = 5000;

            await AssertGivesUp(Client(), NoDelay);
        }

        [Fact]
        public async Task WaitingToRetryIsGivenUpAtTheDeadline()
        {
            _status = 500;

            await AssertGivesUp(Client(), TimeSpan.FromSeconds(5));
            Assert.Equal(1, _answered);
        }

        [Fact]
        public async Task AnUnreachableServerIsGivenUpAtTheDeadline()
        {
            await AssertGivesUp(Client("http://127.0.0.1:1"), NoDelay);
        }

        private static async Task AssertGivesUp(OrangebeardV3Client client, TimeSpan retryDelay)
        {
            var watch = Stopwatch.StartNew();
            Assert.Null(await client.GetTestRunState(Run, TimeSpan.FromSeconds(1), retryDelay));
            Assert.InRange(watch.ElapsedMilliseconds, 0, 3000);
        }

        [Fact]
        public async Task NothingIsAskedWithoutAUsableConfiguration()
        {
            Assert.Null(await new OrangebeardV3Client(_url, Token, "project", false).GetTestRunState(Run));
            Assert.Null(await Client("not a url").GetTestRunState(Run));
            Assert.Empty(_requests);
        }
    }
}
