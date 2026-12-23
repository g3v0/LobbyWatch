namespace LobbyWatch;

public sealed class ScanService
{
    public ScanService(string package, string stateFolder) { }

    public const string EngineVersion = "1.11.1";
    public const string DefinitionsOnly = "definitions-only";
    public string RulesVersion => DefinitionsOnly;
}
