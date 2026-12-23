bool handled = false;
TryRunDiagnostic(args, ref handled);
if (handled)
    return;

if (args is ["--mpq-compare", var mpqMap, var mpqTool])
{
    Environment.ExitCode = await MpqCompare.Run(mpqMap, mpqTool);
    return;
}

if (await BrowserDiscoveryTests.TryRunFixture(args))
    return;
if (args is [var suite] && await TryRunSuite(suite))
    return;

if (args.Length == 2 && args[0] == "--hold")
{
    using var first = File.Open(args[1], FileMode.Open, FileAccess.Read, FileShare.Read);
    using var second = File.Open(args[1], FileMode.Open, FileAccess.Read, FileShare.Read);
    Console.WriteLine("ready");
    Console.ReadLine();
    second.Dispose();
    Console.WriteLine("one");
    Console.ReadLine();
    first.Dispose();
    Console.WriteLine("closed");
    Console.ReadLine();
    return;
}
if (args.Length > 0)
{
    Console.Error.WriteLine("Unknown test command or invalid arguments.");
    Environment.ExitCode = 2;
    return;
}
await CoreIntegrationTests.Run();

static async Task<bool> TryRunSuite(string suite)
{
    switch (suite)
    {
        case "--app-model-tests":
            AppModelTests.Run();
            break;
        case "--badge-tests":
            BadgePresentationTests.Run();
            break;
        case "--browser-discovery-tests":
            await BrowserDiscoveryTests.Run();
            break;
        case "--companion-review-tests":
            CompanionReviewTests.Run();
            break;
        case "--companion-transition-tests":
            CompanionTransitionTests.Run();
            break;
        case "--hash-scheduling-tests":
            await HashSchedulingTests.Run();
            break;
        case "--historical-evidence-tests":
            HistoricalEvidenceTests.Run();
            break;
        case "--listing-lifetime-tests":
            ListingLifetimeTests.Run();
            break;
        case "--listing-verification-tests":
            await ListingVerificationTests.Run();
            break;
        case "--lobby-player-tests":
            LobbyPlayerTests.Run();
            break;
        case "--lobby-visit-tests":
            await LobbyVisitTests.Run();
            break;
        case "--local-api-tests":
            await LocalApiTests.Run();
            break;
        case "--map-activity-tests":
            MapActivityTests.Run();
            break;
        case "--map-discovery-tests":
            await MapDiscoveryTests.Run();
            break;
        case "--map-history-view-tests":
            MapHistoryViewTests.Run();
            break;
        case "--map-identity-tests":
            MapIdentityTests.Run();
            break;
        case "--match-history-tests":
            await MatchHistoryTests.Run();
            break;
        case "--menu-tests":
            await MenuTests.Run();
            break;
        case "--mpq-tests":
            MpqTests.Run();
            break;
        case "--native-listing-tests":
            NativeListingTests.Run();
            break;
        case "--native-session-tests":
            NativeSessionTests.Run();
            break;
        case "--observer-tests":
            await ObserverLifecycleTests.Run();
            break;
        case "--player-notes-tests":
            PlayerNotesTests.Run();
            break;
        case "--presentation-tests":
            PresentationTests.Run();
            break;
        case "--rating-history-tests":
            RatingHistoryTests.Run();
            break;
        case "--replay-tests":
            ReplayTests.Run();
            break;
        case "--reputation-tests":
            await ReputationTests.Run();
            break;
        case "--selection-integration-tests":
            await SelectionIntegrationTests.Run();
            break;
        case "--selection-tests":
            SelectionTests.Run();
            break;
        case "--settings-tests":
            SettingsStoreTests.Run();
            break;
        case "--updates-tests":
            await AppUpdateTests.Run();
            break;
        case "--source-tests":
            await SourceTests.Run();
            break;
        default:
            return false;
    }
    return true;
}

partial class Program
{
    static partial void TryRunDiagnostic(string[] args, ref bool handled);
}
