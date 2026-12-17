using System.Text.Json;

namespace Nue.Unified;

internal sealed record Preferences
{
    private static readonly string FileName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NUE", "ui.json");
    internal static Preferences Current { get; set; } = Load();
    internal static Action<string>? Log;
    public string Inspector { get; set; } = "Native";
    public string Command { get; set; } = "Integrated";
    public string Orders { get; set; } = "Native";
    public bool Background { get; set; } = true;
    public bool Icons { get; set; }
    public int? ActiveRgb { get; set; }
    public int? InactiveRgb { get; set; }
    public int? HoverRgb { get; set; }
    public bool HoverTabs { get; set; }
    public bool InjuryHealth { get; set; }
    public bool LastStats { get; set; }
    public bool BottomTabs { get; set; }
    public bool ShowStatus { get; set; } = true;
    public int? ItemRgb { get; set; }
    public string Map { get; set; } = "combined";
    public bool Labels { get; set; } = true;
    public bool Fill { get; set; } = true;

    private static Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(Current));
            File.Move(FileName + ".tmp", FileName, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log?.Invoke($"NUE could not save layout preferences: {e.Message}");
        }
    }
}
