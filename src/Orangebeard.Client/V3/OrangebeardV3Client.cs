using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Orangebeard.Client.V3.ClientUtils;
using Orangebeard.Client.V3.Entity.Attachment;
using Orangebeard.Client.V3.Entity.Log;
using Orangebeard.Client.V3.Entity.Step;
using Orangebeard.Client.V3.Entity.Suite;
using Orangebeard.Client.V3.Entity.Test;
using Orangebeard.Client.V3.Entity.TestRun;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Orangebeard.Client.V3.ClientUtils.Logging;

namespace Orangebeard.Client.V3
{
    internal class OrangebeardV3Client
    {
        private static readonly ILogger Logger = LogManager.Instance.GetLogger<OrangebeardV3Client>();

        /// <summary>For the whole lookup, including retries: callers wait for the answer before they report.</summary>
        internal static readonly TimeSpan TestRunStateTimeout = TimeSpan.FromSeconds(10);

        private readonly HttpClient _restClient;
        private readonly HttpClient _restClientWithoutRetries;
        private readonly string _endpoint;
        private readonly string _projectName;
        private bool _connectionWithOrangebeardIsValid;
        private readonly string _accessToken;
        private volatile string _startFailureReason;

        public OrangebeardV3Client(string endpoint, string accessToken, string projectName,
            bool connectionWithOrangebeardIsValid, string listenerPostfix = null)
            : this(endpoint, accessToken, projectName, connectionWithOrangebeardIsValid, listenerPostfix,
                RetrySettings.Default)
        {
        }

        internal OrangebeardV3Client(string endpoint, string accessToken, string projectName,
            bool connectionWithOrangebeardIsValid, string listenerPostfix, RetrySettings retrySettings)
        {
            _restClient = new HttpClient(new RetryHandler(new HttpClientHandler(), retrySettings))
            {
                Timeout = Timeout.InfiniteTimeSpan // the handler limits the time of each attempt
            };

            var clientVersion = typeof(OrangebeardV3Client).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion.Split('+')[0];

            var clientIdentification = ".Net client/" + clientVersion;
            var userAgent = listenerPostfix != null
                ? clientIdentification + " " + listenerPostfix
                : clientIdentification;

            _restClient.DefaultRequestHeaders.Add("User-Agent", userAgent);
            _restClientWithoutRetries = new HttpClient();
            _restClientWithoutRetries.DefaultRequestHeaders.Add("User-Agent", userAgent);

            _accessToken = accessToken;
            _endpoint = endpoint;
            _projectName = projectName;
            _connectionWithOrangebeardIsValid = connectionWithOrangebeardIsValid;
            if (!connectionWithOrangebeardIsValid)
            {
                _startFailureReason = "The Orangebeard configuration is incomplete";
            }
        }

        private HttpRequestMessage CreateRequest(
            HttpMethod method, string url, object content = null, MediaTypeHeaderValue contentType = null)
        {
            if (contentType == null)
            {
                contentType = new MediaTypeHeaderValue("application/json");
            }

            var request = new HttpRequestMessage(method, $"{_endpoint}/listener/v3/{_projectName}/{url}");

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            switch (content)
            {
                case null:
                    return request;
                case MultipartFormDataContent dataContent:
                    request.Content = dataContent;
                    break;
                default:
                    request.Content = new StringContent(JsonConvert.SerializeObject(content));
                    break;
            }

            request.Content.Headers.ContentType = contentType;

            return request;
        }

        private static void HandleException(Exception e, string failedMethod)
        {
            if (e is ReportingStoppedException) return; // logged once, when it stopped

            Logger.Error(
                $"[ORANGEBEARD] Connection failed for {failedMethod}.{Environment.NewLine}    {e.GetType().Name}:{e.Message}");
        }

        public async Task<Guid?> StartTestRun(StartTestRun testRun)
        {
            if (!_connectionWithOrangebeardIsValid) return null;

            try
            {
                var request = CreateRequest(HttpMethod.Post, $"test-run/start", testRun);
                var response = await _restClient.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync();
                    return JsonConvert.DeserializeObject<Guid>(responseBody);
                }

                _startFailureReason = $"HTTP {(int)response.StatusCode}";
            }
            catch (Exception e)
            {
                HandleException(e, "StartTestRun");
                _startFailureReason = FailureReason(e);
                _connectionWithOrangebeardIsValid = false;
            }

            return null;
        }

        /// <summary>The HTTP status when the exception carries one (the retry handler throws on non-success), else its class.</summary>
        private static string FailureReason(Exception e)
        {
            var match = System.Text.RegularExpressions.Regex.Match(e.Message ?? "", @"\b([1-5]\d\d)\b");
            return match.Success ? "HTTP " + match.Groups[1].Value : e.GetType().Name;
        }

        public async Task StartAnnouncedTestRun(Guid testRunUuid)
        {
            if (_connectionWithOrangebeardIsValid)
            {
                try
                {
                    var request = CreateRequest(HttpMethod.Put, $"test-run/start/{testRunUuid}");
                    await _restClient.SendAsync(request);
                }
                catch (Exception e)
                {
                    HandleException(e, "StartAnnounced");
                }
            }
        }

        /// <summary>
        /// Asks whether a run is still open, for example before reporting to a run that another process started. Takes at
        /// most 10 seconds, never throws and never disables reporting. The result is null when there is no usable answer
        /// (older server, no access, unreachable, timeout).
        /// </summary>
        public Task<TestRunState?> GetTestRunState(Guid testRunUuid)
        {
            return GetTestRunState(testRunUuid, TestRunStateTimeout, TimeSpan.FromSeconds(1));
        }

        internal async Task<TestRunState?> GetTestRunState(Guid testRunUuid, TimeSpan timeout, TimeSpan retryDelay)
        {
            if (!_connectionWithOrangebeardIsValid) return null;

            using (var deadline = new CancellationTokenSource(timeout))
            {
                try
                {
                    while (true)
                    {
                        try
                        {
                            using (var request = CreateRequest(HttpMethod.Get, $"test-run/state/{testRunUuid}"))
                            using (var response = await _restClientWithoutRetries.SendAsync(request, deadline.Token).ConfigureAwait(false))
                            {
                                if (response.IsSuccessStatusCode)
                                {
                                    return ParseTestRunState(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                                }

                                var status = (int)response.StatusCode;
                                if (status < 500 && status != 408 && status != 429) return null;
                            }
                        }
                        catch (HttpRequestException)
                        {
                            // connection problem: worth a retry
                        }

                        await Task.Delay(retryDelay, deadline.Token).ConfigureAwait(false);
                        retryDelay = TimeSpan.FromTicks(retryDelay.Ticks * 2);
                    }
                }
                catch (Exception e)
                {
                    Logger.Verbose($"[ORANGEBEARD] Could not get the state of test run {testRunUuid}: {e.GetType().Name}");
                    return null;
                }
            }
        }

        private static TestRunState? ParseTestRunState(string body)
        {
            switch (JObject.Parse(body)["state"]?.ToString())
            {
                case "RUNNING": return TestRunState.Running;
                case "FINISHED": return TestRunState.Finished;
                case "PROCESSED": return TestRunState.Processed;
                case "UNKNOWN": return TestRunState.Unknown;
                default: return null;
            }
        }

        public async Task FinishTestRun(Guid testRunUuid, FinishTestRun finishTestRun)
        {
            await FinishTestRunWithResult(testRunUuid, finishTestRun);
        }

        /// <summary>
        /// Finishes the run and reports what Orangebeard answered: whether the run is known, its id and a link.
        /// Logs the outcome and, when ORANGEBEARD_RUN_INFO_FILE is set, appends a line to that file.
        /// Never throws; the result is Unknown (and no line is written) when the finish was skipped or failed.
        /// </summary>
        public async Task<FinishTestRunResult> FinishTestRunWithResult(Guid testRunUuid, FinishTestRun finishTestRun)
        {
            if (!_connectionWithOrangebeardIsValid)
            {
                return new FinishTestRunResult(testRunUuid, null, FinishTestRunStatus.Unknown, null);
            }

            try
            {
                var request = CreateRequest(HttpMethod.Put, $"test-run/finish/{testRunUuid}", finishTestRun);
                var response = await _restClient.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                var result = FinishTestRunResult.FromResponse(testRunUuid, body, _endpoint, _projectName);
                ReportFinishResult(result);
                return result;
            }
            catch (Exception e)
            {
                HandleException(e, "FinishTestRun");
                return new FinishTestRunResult(testRunUuid, null, FinishTestRunStatus.Unknown, null);
            }
        }

        /// <summary>
        /// Records that the run could not be started, so there was nothing to finish: logs a warning and, when
        /// ORANGEBEARD_RUN_INFO_FILE is set, appends a NOT_STARTED line with the reason.
        /// </summary>
        public FinishTestRunResult RecordRunNotStarted()
        {
            var reason = _startFailureReason ?? "The run was not started";
            var result = new FinishTestRunResult(null, null, FinishTestRunStatus.NotStarted, null);
            Logger.Warn($"[ORANGEBEARD] The test run was not started, so it is not recorded ({reason})");
            RunInfoFile.Append(result, _projectName, _endpoint.TrimEnd('/'), reason);
            return result;
        }

        private void ReportFinishResult(FinishTestRunResult result)
        {
            if (result.IsRecorded)
            {
                Logger.Info(result.Url != null
                    ? $"[ORANGEBEARD] Test run {result.TestRunId} recorded: {result.Url}"
                    : $"[ORANGEBEARD] Test run {result.TestRunUUID} recorded ({result.StatusName()})");
            }
            else if (result.Status == FinishTestRunStatus.NotFound)
            {
                Logger.Warn(
                    $"[ORANGEBEARD] Test run {result.TestRunUUID} is not known by Orangebeard; its results were not recorded");
            }

            RunInfoFile.Append(result, _projectName, _endpoint.TrimEnd('/'));
        }

        public async Task UpdateTestRun(Guid testRunUuid, UpdateTestRun updateTestRun)
        {
            if (_connectionWithOrangebeardIsValid)
            {
                try
                {
                    var request = CreateRequest(HttpMethod.Put, $"test-run/update/{testRunUuid}", updateTestRun);
                    await _restClient.SendAsync(request);
                }
                catch (Exception e)
                {
                    HandleException(e, "UpdateTestRun");
                }
            }
        }

        public async Task<List<Suite>> StartSuite(StartSuite startSuite)
        {
            if (!_connectionWithOrangebeardIsValid) return new List<Suite>();

            try
            {
                var request = CreateRequest(HttpMethod.Post, $"suite/start", startSuite);
                var response = await _restClient.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync();
                    return JsonConvert.DeserializeObject<List<Suite>>(responseBody);
                }
            }
            catch (Exception e)
            {
                HandleException(e, "StartSuite");
            }

            return new List<Suite>();
        }

        public async Task<Guid?> StartTest(StartTest startTest)
        {
            if (!_connectionWithOrangebeardIsValid) return null;

            try
            {
                var request = CreateRequest(HttpMethod.Post, $"test/start", startTest);
                var response = await _restClient.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync();
                    return JsonConvert.DeserializeObject<Guid>(responseBody);
                }
            }
            catch (Exception e)
            {
                HandleException(e, "StartTest");
            }

            return null;
        }

        public async Task FinishTest(Guid testUuid, FinishTest finishTest)
        {
            if (_connectionWithOrangebeardIsValid)
            {
                try
                {
                    var request = CreateRequest(HttpMethod.Put, $"test/finish/{testUuid}", finishTest);
                    await _restClient.SendAsync(request);
                }
                catch (Exception e)
                {
                    HandleException(e, "FinishTest");
                }
            }
        }

        public async Task<Guid?> StartStep(StartStep startStep)
        {
            if (!_connectionWithOrangebeardIsValid) return null;

            try
            {
                var request = CreateRequest(HttpMethod.Post, $"step/start", startStep);
                var response = await _restClient.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync();
                    return JsonConvert.DeserializeObject<Guid>(responseBody);
                }
            }
            catch (Exception e)
            {
                HandleException(e, "StartStep");
            }

            return null;
        }

        public async Task FinishStep(Guid stepUuid, FinishStep finishStep)
        {
            if (_connectionWithOrangebeardIsValid)
            {
                try
                {
                    var request = CreateRequest(HttpMethod.Put, $"step/finish/{stepUuid}", finishStep);
                    await _restClient.SendAsync(request);
                }
                catch (Exception e)
                {
                    HandleException(e, "FinishStep");
                }
            }
        }

        public async Task<Guid?> Log(Log log)
        {
            if (!_connectionWithOrangebeardIsValid) return null;

            try
            {
                var request = CreateRequest(HttpMethod.Post, $"log", log);
                var response = await _restClient.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync();
                    return JsonConvert.DeserializeObject<Guid>(responseBody);
                }
            }
            catch (Exception e)
            {
                HandleException(e, "Log");
            }

            return null;
        }

        public async Task SendLogBatch(List<Log> logs)
        {
            if (_connectionWithOrangebeardIsValid)
            {
                try
                {
                    var request = CreateRequest(HttpMethod.Post, $"log/batch", logs);
                    await _restClient.SendAsync(request);
                }
                catch (Exception e)
                {
                    HandleException(e, "LogBatch");
                }
            }
        }

        public async Task<Guid?> SendAttachment(Attachment attachment)
        {
            if (!_connectionWithOrangebeardIsValid) return null;
            try
            {
                var mpBoundary = Guid.NewGuid().ToString();
                var attachmentMessage = new MultipartFormDataContent(mpBoundary);

                var attachmentContent =
                    new ByteArrayContent(attachment.File.Content, 0, attachment.File.Content.Length);
                attachmentContent.Headers.ContentType = new MediaTypeHeaderValue(attachment.File.ContentType);

                var multiPartContentType = new MediaTypeHeaderValue("multipart/form-data")
                {
                    Parameters = { new NameValueHeaderValue("boundary", mpBoundary) }
                };

                var jsonContent = new StringContent(JsonConvert.SerializeObject(attachment.MetaData), Encoding.UTF8,
                    "application/json");

                attachmentMessage.Add(attachmentContent, "attachment", attachment.File.Name);
                attachmentMessage.Add(jsonContent, "json");

                var request = CreateRequest(HttpMethod.Post, "attachment", attachmentMessage, multiPartContentType);

                var response = await _restClient.SendAsync(request);

                if (response.IsSuccessStatusCode)
                {
                    var responseBody = await response.Content.ReadAsStringAsync();
                    return JsonConvert.DeserializeObject<Guid>(responseBody);
                }
            }
            catch (Exception e)
            {
                HandleException(e, "SendAttachment");
            }

            return null;
        }
    }
}