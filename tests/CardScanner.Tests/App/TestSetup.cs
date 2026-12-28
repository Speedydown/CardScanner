using System.Runtime.CompilerServices;
using CardScanner.App.ViewModels;

namespace CardScanner.Tests.App;

internal static class TestSetup
{
    /// <summary>Geen echte 30-seconden-pogingen van de scanwachtrij in de tests: die zouden na afloop van een test lopen.</summary>
    [ModuleInitializer]
    internal static void NoServerRetries() => ScanQueue.DefaultDelay = _ => new TaskCompletionSource().Task;
}
