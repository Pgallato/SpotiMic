using System.Text.Json;

namespace SpotiMic;

public sealed class Settings
{
    public string? MicDeviceId { get; set; }
    public string? OutputDeviceId { get; set; }
    public int MusicVolume { get; set; } = 40;   // 0-100
    public int MicVolume { get; set; } = 100;    // 0-150
    public string Hotkey { get; set; } = "Ctrl+Alt+M";
    public bool VoiceAgc { get; set; } = true;
    public bool VoiceGate { get; set; } = true;
    public int GateThresholdDb { get; set; } = -45; // -70 à -20
    public bool VoiceDenoise { get; set; } = true;
    public int DenoiseStrictness { get; set; } = 60; // 0-95 : probabilité de voix minimale (%)

    private static string PathFile => Path.Combine(AppContext.BaseDirectory, "settings.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(PathFile))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathFile)) ?? new();
        }
        catch { }
        return new();
    }

    public void Save()
    {
        try { File.WriteAllText(PathFile, JsonSerializer.Serialize(this, Opts)); } catch { }
    }
}
