using Newtonsoft.Json.Linq;
using Orangebeard.Client.V3.ClientUtils.Logging;
using Orangebeard.Client.V3.Entity.TestRun;
using System;
using System.IO;
using System.Text;

namespace Orangebeard.Client.V3.ClientUtils
{
    /// <summary>
    /// Appends one JSON line per run to the file named by ORANGEBEARD_RUN_INFO_FILE, so a later pipeline step can
    /// find the run(s) of this job. Nothing is written when the variable is not set. Failures are logged, never thrown.
    /// </summary>
    internal static class RunInfoFile
    {
        internal const string EnvironmentVariable = "ORANGEBEARD_RUN_INFO_FILE";
        private static readonly ILogger Logger = LogManager.Instance.GetLogger<OrangebeardV3Client>();

        /// <param name="reason">Only for NOT_STARTED: the HTTP status or error class. Never the token.</param>
        // The keys are kept identical across the Orangebeard clients by hand. Add a schema version when anything starts parsing the line.
        internal static void Append(FinishTestRunResult result, string project, string endpoint, string reason = null)
        {
            var path = Environment.GetEnvironmentVariable(EnvironmentVariable);
            if (string.IsNullOrWhiteSpace(path)) return;

            try
            {
                var line = new JObject
                {
                    ["testRunUUID"] = result.TestRunUUID?.ToString(),
                    ["testRunId"] = result.TestRunId,
                    ["status"] = result.StatusName(),
                    ["url"] = result.Url,
                    ["project"] = project,
                    ["endpoint"] = endpoint
                };
                if (reason != null) line["reason"] = reason;

                // one newline-terminated write in append mode: lines of parallel processes do not interleave
                var bytes = new UTF8Encoding(false).GetBytes(line.ToString(Newtonsoft.Json.Formatting.None) + "\n");
                using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception e)
            {
                Logger.Warn($"[ORANGEBEARD] Could not write the run info to {path}: {e.GetType().Name}: {e.Message}");
            }
        }
    }
}
