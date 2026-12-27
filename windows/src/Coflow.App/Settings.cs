using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Coflow.Core;

namespace Coflow.App;

/// <summary>The owner's choices, in %AppData%\Coflow\settings.json. No keys, no text the owner said.</summary>
internal sealed class Settings
{
    /// <summary>True: risky steps ask first. False: nothing asks. Password fields and dangerous shell text stay refused in both.</summary>
    [JsonPropertyName("asks")] public bool Asks { get; set; } = true;
    /// <summary>The talk key: an id from <see cref="Desktop.TalkKeys"/>. Right Alt is AltGr on many layouts, so right Ctrl is the default.</summary>
    [JsonPropertyName("hotkey")] public string Hotkey { get; set; } = Desktop.DefaultTalkKey;
    /// <summary>The typed-box hotkey: an id from <see cref="Desktop.TypeCombos"/>.</summary>
    [JsonPropertyName("typeHotkey")] public string TypeHotkey { get; set; } = Desktop.TypeCombos[0].Id;
    /// <summary>The welcome window was closed with Done once.</summary>
    [JsonPropertyName("welcomed")] public bool Welcomed { get; set; }
    /// <summary>"base.en" or "small.en".</summary>
    [JsonPropertyName("speech")] public string Speech { get; set; } = "base.en";
    /// <summary>"parakeet" (default, recommended) or "whisper".</summary>
    [JsonPropertyName("engine")] public string Engine { get; set; } = "parakeet";
    /// <summary>The microphone's device id, or null for the Windows default.</summary>
    [JsonPropertyName("micDevice")] public string? MicDevice { get; set; }
    /// <summary>Only the Claude plan works on Windows for now. Local models and API keys come later.</summary>
    [JsonPropertyName("model")] public ModelChoice Model { get; set; } = new(ModelKind.Claude);
    /// <summary>
    /// Pictures of the screen: "off", "needed" (the AI asks for one with see, as on the Mac) or "live" (a fresh picture
    /// of the front window goes with every round, so the AI watches the screen as it works).
    /// </summary>
    [JsonPropertyName("pictures")] public string Pictures { get; set; } = "live";
    /// <summary>Work in a window behind the owner's, without their mouse and keyboard, so they can go on meanwhile.</summary>
    [JsonPropertyName("background")] public bool Background { get; set; } = true;
    /// <summary>A soft tick when the hand mouse clicks.</summary>
    [JsonPropertyName("handSound")] public bool HandSound { get; set; } = true;
    /// <summary>Which sounds: one of HandSynth.Names.</summary>
    [JsonPropertyName("handSoundStyle")] public string HandSoundStyle { get; set; } = HandSynth.Names[0];
    /// <summary>The head aims and the hand finishes. Works once the head test was done.</summary>
    [JsonPropertyName("headAim")] public bool HeadAim { get; set; } = true;
    /// <summary>The head test: for each dot eight measurements of the face and where the dot was. Null: not done.</summary>
    [JsonPropertyName("headShown")] public double[][]? HeadShown { get; set; }
    /// <summary>The same for the owner's latest clicks.</summary>
    [JsonPropertyName("headClicked")] public double[][]? HeadClicked { get; set; }
    /// <summary>The desktop the head test was done on. On another one it would point to the wrong places.</summary>
    [JsonPropertyName("headDesk")] public string? HeadDesk { get; set; }
    /// <summary>Hand movement while the head aims. Separate, because then the hand only does the last bit.</summary>
    [JsonPropertyName("headReach")] public double HeadReach { get; set; } = 1;
    /// <summary>What the hand mouse learned about its owner's speed (HandGain). Null: nothing yet.</summary>
    [JsonPropertyName("handCurve")] public double[]? HandGains { get; set; }
    /// <summary>How far the pointer goes when the hand mouse moves. 1 is normal.</summary>
    [JsonPropertyName("handReach")] public double HandSpeed { get; set; } = 1;
    /// <summary>Ask GitHub once a day for a newer Coflow. On by default.</summary>
    [JsonPropertyName("checkUpdates")] public bool CheckUpdates { get; set; } = true;
    /// <summary>Share anonymous usage data (off by default). See <see cref="Usage"/> and the README's privacy section.</summary>
    [JsonPropertyName("analytics")] public bool Analytics { get; set; }

    /// <summary>
    /// Coflow was called OsmoDive. Its settings, logs and speech models move over once, before anything reads them, so nothing
    /// has to be set up or downloaded again. A folder that exists under the new name already is left as it is.
    /// </summary>
    public static void MoveOldFolders()
    {
        if (CheckFolder is not null) return;
        foreach (var root in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            var from = Path.Combine(Environment.GetFolderPath(root), "OsmoDive");
            var to = Path.Combine(Environment.GetFolderPath(root), "Coflow");
            try { if (Directory.Exists(from) && !Directory.Exists(to)) Directory.Move(from, to); }
            catch (Exception e) { Native.Log("move old folder", e); }
        }
    }

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Coflow");
    /// <summary>Set by the checks, so that they never write into the owner's lessons, programs or logs.</summary>
    internal static string? CheckFolder;
    public static string LocalFolder => CheckFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coflow");
    private static string File => Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string HotkeyName => Desktop.Talk(Hotkey).Name;

    public static Settings Load()
    {
        try
        {
            if (System.IO.File.Exists(File) && JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File), Options) is { } s)
            {
                if (!Desktop.TalkKeys.Any(k => k.Id == s.Hotkey)) s.Hotkey = Desktop.DefaultTalkKey;
                if (!Desktop.TypeCombos.Any(c => c.Id == s.TypeHotkey)) s.TypeHotkey = Desktop.TypeCombos[0].Id;
                if (s.Engine is not ("parakeet" or "whisper")) s.Engine = "parakeet";
                if (s.Speech is not ("base.en" or "small.en")) s.Speech = "base.en";
                if (s.Pictures is not ("off" or "needed" or "live")) s.Pictures = "live";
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
        Usage.Saved(this);
    }
}
