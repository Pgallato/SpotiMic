using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.Variables;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Model.Surfaces;

namespace SpotiMic.MacroDeck;

/// <summary>Ce que SpotiMic montre à Macro Deck à un instant donné (lu depuis un thread du pool).</summary>
public readonly record struct LinkState(
    bool Running,          // audio démarré (micro + câble trouvés)
    bool SourceAttached,  // application source captée
    bool MusicOn,          // musique envoyée dans le micro Discord
    bool VoiceActive,      // ta voix passe vraiment (porte + anti-bruits ouverts)
    int MusicLevel,        // 0-100 : niveau de la musique envoyée (0 si coupée)
    int VoiceLevel,        // 0-100 : niveau de ta voix
    int MicVolume);        // 0-150 : curseur « Ta voix » (100 = normal)

/// <summary>
/// L'intégration que SpotiMic déclare à Macro Deck : variables en direct + actions sur la musique.
/// Les valeurs viennent de <see cref="MacroDeckLink"/>, qui demande une relecture dès qu'elles changent.
/// </summary>
public sealed class SpotiMicIntegration(MacroDeckLink link) : IPluginIntegration, IVariableProvider, IWidgetTypeProvider, IUiProvider
{
    // ---------- Widgets « Visualiseur », « Bouton musique » et « Ta voix » ----------

    string IWidgetTypeProvider.ProviderName => "SpotiMic";

    public IReadOnlyList<WidgetTypeDescriptor> GetWidgetTypes() => [VisualizerWidget.Descriptor, MusicButtonWidget.Descriptor, MicVolumeWidget.Descriptor];

    async Task IWidgetTypeProvider.InitializeAsync(IWidgetTypeProviderContext context, CancellationToken cancellationToken)
    {
        foreach (var descriptor in GetWidgetTypes())
            await context.RegisterWidgetTypeAsync(descriptor, cancellationToken);
    }

    public IReadOnlyList<UiSurfaceDeclaration> Surfaces { get; } =
    [
        new() { Kind = "widget", SessionMode = "shared" },
        new() { Kind = "preview", SessionMode = "shared" },
    ];

    public async Task<IUiSession?> CreateSessionAsync(UiSessionRequest request, CancellationToken cancellationToken)
    {
        var surface = request.Surface;
        string type = surface.Attributes != null && surface.Attributes.TryGetValue("widgetType", out var t)
                      && t.ValueKind == System.Text.Json.JsonValueKind.String ? t.GetString() ?? "" : "";
        if (surface.Kind is not ("widget" or "preview")) return null;
        if (VisualizerWidget.Matches(type)) return VisualizerWidget.CreateSession(surface, link);
        if (MusicButtonWidget.Matches(type)) return await MusicButtonWidget.CreateSessionAsync(surface, link, cancellationToken);
        if (MicVolumeWidget.Matches(type)) return await MicVolumeWidget.CreateSessionAsync(surface, link, cancellationToken);
        return null;
    }

    // Ids locaux : stockés dans les profils Macro Deck, ne jamais les renommer.
    public const string IdRunning = "running", IdSpotify = "spotify-attached", IdMusicOn = "music-on",
                        IdVoiceActive = "voice-active", IdMusicLevel = "music-level", IdVoiceLevel = "voice-level",
                        IdMicVolume = "mic-volume";

    private static readonly TimeSpan LevelRefresh = TimeSpan.FromMilliseconds(250);
    private static LocalizedText T(string s) => LocalizedText.FromLiteral(s);

    public IReadOnlyList<IActionDefinition> Actions { get; } =
    [
        new MusicAction(link, "toggle-music", "Basculer la musique", "Active ou coupe la musique envoyée dans le micro Discord.", null),
        new MusicAction(link, "music-on", "Activer la musique", "Envoie la musique captée dans le micro Discord.", true),
        new MusicAction(link, "music-off", "Couper la musique", "Seule ta voix passe dans le micro Discord.", false),
    ];

    public IReadOnlyList<VariableDefinition> Variables { get; } = [.. BaseVariables];

    private static readonly VariableDefinition[] BaseVariables =
    [
        VariableDefinition.Eager("spotimic_running", VariableType.Boolean) with
            { Id = IdRunning, DisplayName = T("SpotiMic actif"), Description = T("L'audio tourne (micro et câble virtuel trouvés).") },
        VariableDefinition.Eager("spotimic_spotify_attached", VariableType.Boolean) with
            { Id = IdSpotify, DisplayName = T("Source captée"), Description = T("SpotiMic capte l'application choisie (Spotify par défaut).") },
        VariableDefinition.Eager("spotimic_music_on", VariableType.Boolean) with
        {
            Id = IdMusicOn, DisplayName = T("Musique envoyée"),
            Description = T("La musique captée est envoyée dans le micro Discord."),
            Write = new VariableWriteCapability(),
        },
        VariableDefinition.Eager("spotimic_voice_active", VariableType.Boolean) with
            { Id = IdVoiceActive, DisplayName = T("Voix qui passe"), Description = T("Discord reçoit ta voix en ce moment.") },
        VariableDefinition.Eager("spotimic_music_level", VariableType.Numeric, refreshInterval: LevelRefresh) with
        {
            Id = IdMusicLevel, DisplayName = T("Niveau de la musique"), Description = T("Musique envoyée à Discord (0 si coupée)."),
            Unit = "%", SemanticKind = VariableSemanticKinds.Percentage,
        },
        VariableDefinition.Eager("spotimic_voice_level", VariableType.Numeric, refreshInterval: LevelRefresh) with
        {
            Id = IdVoiceLevel, DisplayName = T("Niveau de la voix"), Description = T("Niveau de ta voix après traitement."),
            Unit = "%", SemanticKind = VariableSemanticKinds.Percentage,
        },
        VariableDefinition.Eager("spotimic_mic_volume", VariableType.Numeric) with
        {
            Id = IdMicVolume, DisplayName = T("Volume de ta voix"),
            Description = T("Curseur « Ta voix » de SpotiMic (100 = normal, jusqu'à 150)."),
            Unit = "%", SemanticKind = VariableSemanticKinds.Percentage, Write = new VariableWriteCapability(),
        },
    ];

    private static bool? AsBool(object? value) => value switch
    {
        bool b => b,
        string str when bool.TryParse(str, out var b) => b,
        double or int or long => Convert.ToDouble(value) != 0,
        _ => null,
    };

    public ValueTask<VariableReading> ReadAsync(string localId, CancellationToken cancellationToken = default)
    {
        var s = link.Current;
        return ValueTask.FromResult(localId switch
        {
            IdRunning => VariableReading.Of(s.Running),
            IdSpotify => VariableReading.Of(s.SourceAttached),
            IdMusicOn => VariableReading.Of(s.MusicOn),
            IdVoiceActive => VariableReading.Of(s.VoiceActive),
            IdMusicLevel => VariableReading.Of(s.MusicLevel, 0, 100, 1),
            IdVoiceLevel => VariableReading.Of(s.VoiceLevel, 0, 100, 1),
            IdMicVolume => VariableReading.Of(s.MicVolume, 0, MacroDeckLink.MicVolumeMax, 1),
            _ => VariableReading.Unavailable,
        });
    }

    public async ValueTask<VariableWriteResult> SetValueAsync(string localId, object? value, CancellationToken cancellationToken = default)
    {
        if (localId == IdMicVolume)
        {
            double? v = value switch
            {
                double d => d, int n => n, long l => l, float f => f,
                string str when double.TryParse(str, System.Globalization.NumberStyles.Float,
                                                System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
                _ => null,
            };
            if (v is null) return VariableWriteResult.InvalidValue();
            await link.SetMicVolumeAsync((int)Math.Round(v.Value));
            return VariableWriteResult.Applied();
        }
        if (localId != IdMusicOn) return VariableWriteResult.NotWritable();
        bool? on = AsBool(value);
        if (on is null) return VariableWriteResult.InvalidValue();
        await link.SetMusicAsync(on.Value);
        return VariableWriteResult.Applied();
    }

    public Task InitializeAsync(IIntegrationContext context)
    {
        link.Attach(context);
        return Task.CompletedTask;
    }

    public Task ShutdownAsync()
    {
        link.Detach();
        return Task.CompletedTask;
    }

    /// <summary>Action sur la musique ; un bouton qui l'utilise peut afficher l'état réel (ON / OFF).</summary>
    private sealed class MusicAction(MacroDeckLink link, string id, string name, string description, bool? target)
        : IActionDefinition, IStateProviderActionDefinition, IActionExecutor
    {
        private static readonly IReadOnlyList<ActionStateDefinition> States =
        [
            new("off", T("OFF")) { DefaultAppearance = new ActionStateAppearance { Label = "Musique OFF", BackgroundColor = "#2a2d34" } },
            new("on", T("ON")) { DefaultAppearance = new ActionStateAppearance { Label = "Musique ON", BackgroundColor = "#1db954" } },
        ];

        public string Id => id;
        public LocalizedText Name => T(name);
        public LocalizedText Description => T(description);
        public IReadOnlyList<ActionParameter> Parameters { get; } = [];
        public MacroDeckPlatform Platforms => MacroDeckPlatform.Windows;
        public TimeSpan StatePollInterval => TimeSpan.FromMilliseconds(300);

        public IActionExecutor CreateExecutor() => this;

        public async Task<ActionResult> ExecuteAsync(ActionExecutionContext context)
        {
            bool on = target ?? !link.Current.MusicOn;
            await link.SetMusicAsync(on);
            return ActionResult.Success(on ? "on" : "off");
        }

        public Task<ActionStateSnapshot?> GetActionStateAsync(IReadOnlyDictionary<string, object?> parameters,
                                                             CancellationToken cancellationToken) =>
            Task.FromResult<ActionStateSnapshot?>(new(States, link.Current.MusicOn ? "on" : "off"));
    }
}
