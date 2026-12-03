using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Orangebeard.Client.V3;
using Orangebeard.Client.V3.Entity.TestRun;
using Orangebeard.Client.V3.OrangebeardConfig;
using Xunit;

namespace Orangebeard.Client.Tests
{
    public class AccessTokenTests
    {
        private const string PersonalAccessToken = "obp_personalToken_123-abc";
        private const string ListenerToken = "722f2956-4ef9-455f-a8aa-2be5408ec6d0";

        [Theory]
        [InlineData(PersonalAccessToken)]
        [InlineData(ListenerToken)]
        public async Task TheTokenIsSentAsBearerToken(string token)
        {
            var authorization = await AuthorizationSentBy(url => new OrangebeardAsyncV3Client(url, token, "project", true));

            Assert.Equal("Bearer " + token, authorization);
        }

        [Fact]
        public async Task AListenerTokenCanStillBeGivenAsGuid()
        {
#pragma warning disable CS0618
            var authorization = await AuthorizationSentBy(
                url => new OrangebeardAsyncV3Client(url, Guid.Parse(ListenerToken), "project", true));
#pragma warning restore CS0618

            Assert.Equal("Bearer " + ListenerToken, authorization);
        }

        [Fact]
        public async Task APersonalAccessTokenFromTheConfigurationIsUsed()
        {
            var authorization = await AuthorizationSentBy(url =>
            {
                Environment.SetEnvironmentVariable("orangebeard.endpoint", url);
                Environment.SetEnvironmentVariable("orangebeard.accessToken", " " + PersonalAccessToken + " ");
                Environment.SetEnvironmentVariable("orangebeard.project", "project");
                Environment.SetEnvironmentVariable("orangebeard.testset", "set");
                return new OrangebeardAsyncV3Client(new OrangebeardConfiguration());
            });

            Assert.Equal("Bearer " + PersonalAccessToken, authorization);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("  ")]
        public void AMissingTokenIsRefused(string token)
        {
            Assert.Throws<ArgumentException>(() => new OrangebeardAsyncV3Client("http://localhost", token, "project", true));
        }

        private static async Task<string> AuthorizationSentBy(Func<string, OrangebeardAsyncV3Client> createClient)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            using var server = new HttpListener();
            server.Prefixes.Add($"http://localhost:{port}/");
            server.Start();
            var request = server.GetContextAsync();

            createClient($"http://localhost:{port}").StartTestRun(new StartTestRun { TestSetName = "set" });

            Assert.Same(request, await Task.WhenAny(request, Task.Delay(TimeSpan.FromSeconds(20))));
            var context = await request;
            var authorization = context.Request.Headers["Authorization"];
            var body = Encoding.UTF8.GetBytes("\"" + Guid.NewGuid() + "\"");
            context.Response.StatusCode = 201;
            context.Response.OutputStream.Write(body, 0, body.Length);
            context.Response.Close();
            return authorization;
        }
    }
}
