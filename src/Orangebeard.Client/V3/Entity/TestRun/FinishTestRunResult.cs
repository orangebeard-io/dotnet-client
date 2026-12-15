using System;

namespace Orangebeard.Client.V3.Entity.TestRun
{
    /// <summary>
    /// What Orangebeard answered to a finish request.
    /// </summary>
    public enum FinishTestRunStatus
    {
        /// <summary>No usable answer: an older server, an unreadable body, an unknown status, or the finish was skipped.</summary>
        Unknown,

        /// <summary>The run is known and will be finished (not "finished" yet).</summary>
        Accepted,

        /// <summary>The start is still being processed: the finish was queued, but this is unconfirmed.</summary>
        Queued,

        /// <summary>The run was finished earlier (remembered for 24h).</summary>
        AlreadyFinished,

        /// <summary>Orangebeard does not know this run: nothing was recorded.</summary>
        NotFound,

        /// <summary>Client side: the run could not be started, so there was nothing to finish.</summary>
        NotStarted
    }

    public class FinishTestRunResult
    {
        public FinishTestRunResult(Guid? testRunUuid, long? testRunId, FinishTestRunStatus status, string url)
        {
            TestRunUUID = testRunUuid;
            TestRunId = testRunId;
            Status = status;
            Url = url;
        }

        public Guid? TestRunUUID { get; }

        /// <summary>Null when Orangebeard does not know the id (yet).</summary>
        public long? TestRunId { get; }

        public FinishTestRunStatus Status { get; }

        /// <summary>Link to the run in Orangebeard; null when the id is not known.</summary>
        public string Url { get; }

        /// <summary>True when Orangebeard has (or will have) the run: Accepted, Queued or AlreadyFinished.</summary>
        public bool IsRecorded => Status == FinishTestRunStatus.Accepted || Status == FinishTestRunStatus.Queued ||
                                  Status == FinishTestRunStatus.AlreadyFinished;

        internal string StatusName()
        {
            switch (Status)
            {
                case FinishTestRunStatus.Accepted: return "ACCEPTED";
                case FinishTestRunStatus.Queued: return "QUEUED";
                case FinishTestRunStatus.AlreadyFinished: return "ALREADY_FINISHED";
                case FinishTestRunStatus.NotFound: return "NOT_FOUND";
                case FinishTestRunStatus.NotStarted: return "NOT_STARTED";
                default: return "UNKNOWN";
            }
        }

        /// <summary>Tolerant: an empty or unreadable body, an unknown status or unknown fields never throw.</summary>
        internal static FinishTestRunResult FromResponse(Guid testRunUuid, string body, string endpoint,
            string projectName)
        {
            var status = FinishTestRunStatus.Unknown;
            long? testRunId = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(body))
                {
                    var json = Newtonsoft.Json.Linq.JToken.Parse(body) as Newtonsoft.Json.Linq.JObject;
                    if (json != null)
                    {
                        switch ((string)(json["status"]?.Type == Newtonsoft.Json.Linq.JTokenType.String
                            ? json["status"]
                            : null))
                        {
                            case "ACCEPTED": status = FinishTestRunStatus.Accepted; break;
                            case "QUEUED": status = FinishTestRunStatus.Queued; break;
                            case "ALREADY_FINISHED": status = FinishTestRunStatus.AlreadyFinished; break;
                            case "NOT_FOUND": status = FinishTestRunStatus.NotFound; break;
                        }

                        if (json["testRunId"]?.Type == Newtonsoft.Json.Linq.JTokenType.Integer)
                        {
                            testRunId = (long)json["testRunId"];
                        }
                    }
                }
            }
            catch (Exception)
            {
                status = FinishTestRunStatus.Unknown;
                testRunId = null;
            }

            var url = testRunId.HasValue
                ? $"{endpoint.TrimEnd('/')}/p/{Uri.EscapeDataString(projectName)}/test-results/{testRunId.Value}"
                : null;
            return new FinishTestRunResult(testRunUuid, testRunId, status, url);
        }
    }
}
