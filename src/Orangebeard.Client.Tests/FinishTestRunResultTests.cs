using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Orangebeard.Client.V3;
using Orangebeard.Client.V3.ClientUtils;
using Orangebeard.Client.V3.Entity.TestRun;
using Xunit;

namespace Orangebeard.Client.Tests
{
    // the run info file is selected through an environment variable, which is process wide
    [Collection("RunInfoFile")]
    public class FinishTestRunResultTests : IDisposable
    {
        private const string Token = "obp_personalToken_123-abc";
        private readonly string _directory;
        private readonly string _runInfo;
        private readonly HttpListener _server = new HttpListener();
        private readonly string _url;
        private int _finishStatus = 200;
        private string _finishBody = "";
        private int _startStatus = 201;

        public FinishTestRunResultTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "ob-run-info-" + Guid.NewGuid());
            Directory.CreateDirectory(_directory);
            _runInfo = Path.Combine(_directory, "run-info.jsonl");
            Environment.SetEnvironmentVariable("ORANGEBEARD_RUN_INFO_FILE", _runInfo);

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
            Environment.SetEnvironmentVariable("ORANGEBEARD_RUN_INFO_FILE", null);
            _server.Close();
            Directory.Delete(_directory, true);
        }

        private async Task Serve()
        {
            while (_server.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _server.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }

                var isStart = context.Request.Url.AbsolutePath.EndsWith("/test-run/start");
                var status = isStart ? _startStatus : _finishStatus;
                var text = isStart ? "\"" + Guid.NewGuid() + "\"" : _finishBody;
                var body = Encoding.UTF8.GetBytes(text);
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                context.Response.OutputStream.Write(body, 0, body.Length);
                context.Response.Close();
            }
        }

        private FinishTestRunResult Finish(string body, int status = 200, string project = "my project")
        {
            _finishBody = body;
            _finishStatus = status;
            var client = new OrangebeardAsyncV3Client(_url, Token, project, true);
            var run = client.StartTestRun(new StartTestRun { TestSetName = "set" });
            return client.FinishTestRunWithResult(run, new FinishTestRun());
        }

        private string[] Lines() => File.ReadAllLines(_runInfo).Where(l => l.Length > 0).ToArray();

        [Fact]
        public void AnAcceptedFinishGivesTheIdAndALink()
        {
            var result = Finish("{\"testRunUUID\":\"x\",\"testRunId\":1234,\"status\":\"ACCEPTED\"}");

            Assert.Equal(FinishTestRunStatus.Accepted, result.Status);
            Assert.Equal(1234, result.TestRunId);
            Assert.Equal(_url + "/p/my%20project/test-results/1234", result.Url);
            Assert.True(result.IsRecorded);
        }

        [Theory]
        [InlineData("QUEUED", FinishTestRunStatus.Queued)]
        [InlineData("ALREADY_FINISHED", FinishTestRunStatus.AlreadyFinished)]
        [InlineData("NOT_FOUND", FinishTestRunStatus.NotFound)]
        public void EveryServerStatusIsUnderstood(string status, FinishTestRunStatus expected)
        {
            Assert.Equal(expected, Finish("{\"testRunId\":null,\"status\":\"" + status + "\"}").Status);
        }

        [Theory]
        [InlineData("")]
        [InlineData("{\"status\":\"SOMETHING_NEW\",\"testRunId\":9,\"extra\":{\"a\":1}}")]
        [InlineData("<html>gateway</html>")]
        [InlineData("[1,2")]
        [InlineData("[1]")]
        [InlineData("\"just a string\"")]
        [InlineData("{\"status\":\"NOT_STARTED\"}")]
        [InlineData("{\"status\":5}")]
        public void AnUnusableAnswerIsUnknownAndDoesNotThrow(string body)
        {
            Assert.Equal(FinishTestRunStatus.Unknown, Finish(body).Status);
        }

        [Fact]
        public void UnknownFieldsAreIgnored()
        {
            Assert.Equal(FinishTestRunStatus.Accepted,
                Finish("{\"status\":\"ACCEPTED\",\"testRunId\":9,\"extra\":{\"a\":1}}").Status);
        }

        [Fact]
        public void ALineIsAppendedPerRunWithTheDocumentedKeys()
        {
            Finish("{\"testRunId\":1,\"status\":\"ACCEPTED\"}");
            Finish("{\"status\":\"NOT_FOUND\"}");

            var lines = Lines();
            Assert.Equal(2, lines.Length);
            var first = JObject.Parse(lines[0]);
            Assert.Equal(new[] { "testRunUUID", "testRunId", "status", "url", "project", "endpoint" },
                first.Properties().Select(p => p.Name).ToArray());
            Assert.Equal(1, (int)first["testRunId"]);
            Assert.Equal("ACCEPTED", (string)first["status"]);
            Assert.Equal("my project", (string)first["project"]);
            Assert.Equal(_url, (string)first["endpoint"]);
            Assert.Equal("NOT_FOUND", (string)JObject.Parse(lines[1])["status"]);
        }

        [Fact]
        public void NothingIsWrittenWhenTheVariableIsNotSet()
        {
            Environment.SetEnvironmentVariable("ORANGEBEARD_RUN_INFO_FILE", null);

            Finish("{\"testRunId\":1,\"status\":\"ACCEPTED\"}");

            Assert.False(File.Exists(_runInfo));
        }

        [Fact]
        public void AFileThatCannotBeWrittenDoesNotBreakTheFinish()
        {
            Environment.SetEnvironmentVariable("ORANGEBEARD_RUN_INFO_FILE",
                Path.Combine(_directory, "missing-dir", "run-info.jsonl"));

            Assert.Equal(FinishTestRunStatus.Accepted,
                Finish("{\"testRunId\":1,\"status\":\"ACCEPTED\"}").Status);
        }

        [Fact]
        public void AFailingFinishWritesNoLine()
        {
            var result = Finish("boom", 500);

            Assert.Equal(FinishTestRunStatus.Unknown, result.Status);
            Assert.False(File.Exists(_runInfo));
        }

        [Fact]
        public void ARunThatCouldNotBeStartedIsRecordedAsNotStarted()
        {
            var client = new OrangebeardAsyncV3Client(_url, Token, "my project", false);
            var run = client.StartTestRun(new StartTestRun { TestSetName = "set" });

            var result = client.FinishTestRunWithResult(run, new FinishTestRun());

            Assert.Equal(FinishTestRunStatus.NotStarted, result.Status);
            var line = JObject.Parse(Lines().Single());
            Assert.Equal("NOT_STARTED", (string)line["status"]);
            Assert.Equal(JTokenType.Null, line["testRunUUID"].Type);
            Assert.Equal("my project", (string)line["project"]);
            Assert.False(string.IsNullOrEmpty((string)line["reason"]));
            Assert.DoesNotContain(Token, File.ReadAllText(_runInfo));
        }

        [Fact]
        public void TheReasonOfAFailedStartIsTheHttpStatusNeverTheToken()
        {
            _startStatus = 401;
            var fastRetries = new RetrySettings(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(10));
            var client = new OrangebeardAsyncV3Client(
                new OrangebeardV3Client(_url, Token, "my project", true, null, fastRetries));
            var run = client.StartTestRun(new StartTestRun { TestSetName = "set" });

            var result = client.FinishTestRunWithResult(run, new FinishTestRun());

            Assert.Equal(FinishTestRunStatus.NotStarted, result.Status);
            var line = JObject.Parse(Lines().Single());
            Assert.Equal("HTTP 401", (string)line["reason"]);
            Assert.DoesNotContain(Token, File.ReadAllText(_runInfo));
        }

        [Fact]
        public void TheOldFinishMethodStillFinishes()
        {
            _finishBody = "{\"testRunId\":3,\"status\":\"ACCEPTED\"}";
            var client = new OrangebeardAsyncV3Client(_url, Token, "my project", true);
            var run = client.StartTestRun(new StartTestRun { TestSetName = "set" });

            client.FinishTestRun(run, new FinishTestRun());

            Assert.Equal(3, (int)JObject.Parse(Lines().Single())["testRunId"]);
        }
    }
}
