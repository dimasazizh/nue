using System.Text.Json;

namespace Nue.Unified;

internal static class NueFiles
{
    private static string Location(string name)
    {
        var documents=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(documents)) throw new IOException("Documents folder is unavailable.");
        return Path.Combine(documents,"Kenshi","NUE",name);
    }

    internal static T? Read<T>(string name) where T:class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(Location(name))); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    internal static void Write<T>(string name,T value)
    {
        try
        {
            var file=Location(name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temp,JsonSerializer.Serialize(value));
                File.Move(temp,file,true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Preferences.Log?.Invoke($"NUE could not save {name}: {e.Message}");
        }
    }
}

internal sealed record Preferences
{
    internal static Preferences Current { get; set; } = new();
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

    internal static void Load()
    {
        try
        {
            if (NueFiles.Read<Preferences>("ui.json") is {} saved) { Current=saved; return; }
            var legacy=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NUE","ui.json");
            if (!File.Exists(legacy)) return;
            Current=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(legacy)) ?? new();
            Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log?.Invoke($"NUE could not read ui.json: {e.Message}");
        }
    }
    internal static void Save()=>NueFiles.Write("ui.json",Current);
}
