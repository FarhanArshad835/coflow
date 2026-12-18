using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OsmoDive.Core;

namespace OsmoDive.App;

/// <summary>The owner's choices, in %AppData%\OsmoDive\settings.json. No keys, no text the owner said.</summary>
internal sealed class Settings
{
    /// <summary>True: risky steps ask first. False: nothing asks. Password fields and dangerous shell text stay refused in both.</summary>
    [JsonPropertyName("asks")] public bool Asks { get; set; } = true;
    /// <summary>"rightctrl" or "rightalt". Right Alt is AltGr on many layouts, so it is not the default.</summary>
    [JsonPropertyName("hotkey")] public string Hotkey { get; set; } = "rightctrl";
    /// <summary>"base.en" or "small.en".</summary>
    [JsonPropertyName("speech")] public string Speech { get; set; } = "base.en";
    /// <summary>Only the Claude plan works on Windows for now. Local models and API keys come later.</summary>
    [JsonPropertyName("model")] public ModelChoice Model { get; set; } = new(ModelKind.Claude);

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OsmoDive");
    public static string LocalFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OsmoDive");
    private static string File => Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string HotkeyName => Hotkey == "rightalt" ? "right Alt" : "right Ctrl";

    public static Settings Load()
    {
        try
        {
            if (System.IO.File.Exists(File) && JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File), Options) is { } s)
            {
                if (s.Hotkey is not ("rightctrl" or "rightalt")) s.Hotkey = "rightctrl";
                if (s.Speech is not ("base.en" or "small.en")) s.Speech = "base.en";
                // Later: local models and API keys. Until then a saved choice of another AI falls back to the Claude plan.
                if (s.Model.Kind != ModelKind.Claude) s.Model = new ModelChoice(ModelKind.Claude);
                return s;
            }
        }
        catch (Exception e) { Native.Log("settings", e); }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = File + ".tmp";
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            System.IO.File.Move(temp, File, true);
        }
        catch (Exception e) { Native.Log("save settings", e); }
    }
}
