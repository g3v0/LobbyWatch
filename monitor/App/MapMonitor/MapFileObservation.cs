// These labels are also stored verbatim in map-file history.
internal static class MapFileObservation
{
    public const string HeldOpen = "Held open by Warcraft III";
    public const string Uncertain = "Observation uncertain";
    public const string Paused = "Observation paused";
    public const string MonitoringPaused = "Monitoring paused";
    public const string DetectionDisabled = "Open-map detection disabled";
    public const string PreviouslyObserved = "Previously observed";
    public const string NoLongerObserved = "No longer observed";
    public const string LocalFile = "Local map file";
    public const string WaitingForLocalMap = "Waiting for local map";
    public const string ManualScan = "Manual scan";
    public const string CreateGameSelection = "Selected on the Create Game screen";

    public static bool CanSuspendOpenFileChecks(string observation) => observation is HeldOpen or Uncertain or Paused;

    // A row paused by the monitoring switch still belongs to handle polling
    // when checks resume, even before the next sample confirms the handle.
    public static bool TracksOpenFile(string observation) =>
        CanSuspendOpenFileChecks(observation) || observation == MonitoringPaused;

    public static bool HasEnded(string observation) => observation is PreviouslyObserved or NoLongerObserved;
}
