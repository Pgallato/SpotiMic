using System.Text.Json;

namespace SpotiMic;

public sealed class Settings
{
    /// <summary>Micro utilisé en ce moment (choix manuel ou automatique).</summary>
    public string? MicDeviceId { get; set; } = "";
    /// <summary>Ancien réglage (nom du micro choisi), repris dans l'historique au premier lancement.</summary>
    public string? MicDeviceName { get; set; }
    /// <summary>Micro par défaut : l'app y revient dès qu'il est branché. "" = le micro par défaut de Windows ; null = pas encore réglé.</summary>
    public string? DefaultMicId { get; set; }
    /// <summary>Tous les micros déjà utilisés par l'app (même débranchés).</summary>
    public List<KnownMic> KnownMics { get; set; } = [];
    public string? OutputDeviceId { get; set; }
    public string? OutputDeviceName { get; set; }
    public int MusicVolume { get; set; } = 40;   // 0-100
    public int MicVolume { get; set; } = 100;    // 0-150
    public string Hotkey { get; set; } = "Ctrl+Alt+M";
    public bool VoiceAgc { get; set; } = true;
    public bool VoiceGate { get; set; } = true;
    public int GateThresholdDb { get; set; } = -45; // -70 à -20
    public bool VoiceDenoise { get; set; } = true;
    public int DenoiseStrictness { get; set; } = 60; // 0-95 : probabilité de voix minimale (%)
    /// <summary>Application dont le son est envoyé : nom du processus sans « .exe », et nom affiché.</summary>
    public string SourceApp { get; set; } = "Spotify";
    public string SourceName { get; set; } = "Spotify";
    /// <summary>Pendant le test du micro : baisser l'application source dans tes oreilles (tu n'entends que ce que reçoit Discord).</summary>
    public bool MuteSpotifyWhileTesting { get; set; }
    /// <summary>Volume d'avant le test (mélangeur Windows) des applications encore baissées ; sert à le remettre après un arrêt brutal.</summary>
    public Dictionary<string, float> VolumesBeforeTest { get; set; } = [];
    /// <summary>Ancien réglage (Spotify seulement), repris dans <see cref="VolumesBeforeTest"/> au chargement.</summary>
    public float? SpotifyVolumeBeforeTest { get; set; }
    /// <summary>Se relier à Macro Deck (état en direct et actions sur un deck, ex. un téléphone).</summary>
    public bool MacroDeckEnabled { get; set; } = true;

    private static string PathFile => Path.Combine(AppContext.BaseDirectory, "settings.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(PathFile))
                return Migrate(JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathFile)) ?? new());
        }
        catch { }
        return new();
    }

    private static Settings Migrate(Settings s)
    {
        if (string.IsNullOrWhiteSpace(s.SourceApp)) s.SourceApp = s.SourceName = "Spotify";
        if (string.IsNullOrWhiteSpace(s.SourceName)) s.SourceName = s.SourceApp;
        s.VolumesBeforeTest ??= [];
        if (s.SpotifyVolumeBeforeTest is float v) s.VolumesBeforeTest["Spotify"] = v;
        s.SpotifyVolumeBeforeTest = null;
        return s;
    }

    public void Save()
    {
        try { File.WriteAllText(PathFile, JsonSerializer.Serialize(this, Opts)); } catch { }
    }

    /// <summary>Ajoute ou met à jour un micro dans l'historique. Renvoie true si quelque chose a changé.</summary>
    public bool RememberMic(string id, string name, bool used)
    {
        var k = KnownMics.FirstOrDefault(m => m.Id == id);
        if (k == null)
        {
            if (!used) return false; // l'historique ne contient que les micros réellement utilisés
            KnownMics.Add(new KnownMic { Id = id, Name = name, LastSeen = DateTime.Now });
            return true;
        }
        bool changed = k.Name != name || (DateTime.Now - k.LastSeen).TotalMinutes >= 1;
        k.Name = name;
        k.LastSeen = DateTime.Now;
        return changed;
    }
}

public sealed class KnownMic
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime LastSeen { get; set; }
}
