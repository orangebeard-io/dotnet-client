namespace Orangebeard.Client.V3.Entity.TestRun
{
    /// <summary>What Orangebeard knows about a test run.</summary>
    public enum TestRunState
    {
        /// <summary>The run is open and can be reported to.</summary>
        Running,

        /// <summary>The run was finished; its results are still being stored.</summary>
        Finished,

        /// <summary>The run was finished in the last 24 hours and its results are stored.</summary>
        Processed,

        /// <summary>Orangebeard does not know this run (anymore).</summary>
        Unknown
    }
}
