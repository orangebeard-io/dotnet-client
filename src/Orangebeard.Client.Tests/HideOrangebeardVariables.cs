using System;
using System.Collections;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Orangebeard.Client.Tests
{
    /// <summary>
    /// The pipelines set these variables for the Orangebeard logger, which runs in another process. The tests must not
    /// see them: they would change the configuration under test, and add the runs that the tests make up to the real
    /// run info file.
    /// </summary>
    internal static class HideOrangebeardVariables
    {
        [ModuleInitializer]
        internal static void Hide()
        {
            foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().ToList())
            {
                if (name.StartsWith("orangebeard", StringComparison.OrdinalIgnoreCase))
                {
                    Environment.SetEnvironmentVariable(name, null);
                }
            }
        }
    }
}
