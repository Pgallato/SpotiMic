using System.Text.Json;
using MacroDeck.Localization;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Patches;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;

namespace SpotiMic.MacroDeck;

/// <summary>Niveaux récents (0-100, le plus récent à droite) affichés par le visualiseur du deck.</summary>
public sealed record BarsSnapshot(int[] Music, int[] Voice)
{
    public static BarsSnapshot Empty { get; } = new(new int[MacroDeckLink.BarCount], new int[MacroDeckLink.BarCount]);
}

/// <summary>
/// Widget « Visualiseur » : la même chose que le visualiseur de la fenêtre SpotiMic — une rangée de
/// barres arrondies vertes (musique envoyée) au-dessus d'une rangée bleue (ta voix), qui défilent.
/// Dessiné par Macro Deck lui-même (formes « capsule »), mis à jour à chaque échantillon.
/// </summary>
internal static class VisualizerWidget
{
    public const string Id = "visualizer";
    private const string MusicColor = "#1ed760", VoiceColor = "#60a5fa";
    private const double MinBar = 0.08; // une barre au repos reste une petite pastille, comme dans l'appli

    private const string DefaultData = "{}";
    private const string Schema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "properties": {
            "backgroundColor": { "type": "string", "description": "Fond du widget, #rrggbb ou transparent. Absent : la tuile du deck." },
            "flows": { "type": "array", "description": "Actions lancées par un appui." },
            "border": { "type": "object", "description": "Bordure dessinée par Macro Deck." }
          }
        }
        """;

    public static WidgetTypeDescriptor Descriptor { get; } =
        new(Id, LocalizedText.FromLiteral("Visualiseur SpotiMic"),
            LocalizedText.FromLiteral("Barres en direct : musique envoyée à Discord (vert) et ta voix (bleu)."),
            DefaultData, Schema, HasConfiguration: false, Metadata: null)
        {
            SupportsFlows = true,
            AppearanceProperties = [WidgetAppearanceProperty.BackgroundColor],
        };

    public static bool Matches(string widgetTypeAttribute) =>
        widgetTypeAttribute == Id || widgetTypeAttribute.EndsWith("::" + Id, StringComparison.Ordinal);

    public static IUiSession CreateSession(UiSurface surface, MacroDeckLink link)
    {
        bool sample = Attr(surface, "sample") is { ValueKind: JsonValueKind.True };
        var state = new UiState<BarsSnapshot>(sample ? Sample() : link.Bars);
        string? background = Attr(surface, "data") is { ValueKind: JsonValueKind.Object } data
                             && data.TryGetProperty("backgroundColor", out var bg) && bg.ValueKind == JsonValueKind.String
            ? bg.GetString() : null;

        var view = new UiView(surface, Build(state, background));
        if (sample) return new Session(view, null);

        void OnBars(BarsSnapshot s) => state.Set(s);
        link.BarsChanged += OnBars;
        return new Session(view, () => link.BarsChanged -= OnBars);
    }

    private static UiStack Build(UiState<BarsSnapshot> state, string? background) => new()
    {
        Key = "spotimic-visualizer",
        Direction = "vertical",
        Fill = true,
        Gap = 0.05,
        Padding = UiSize.FromBasis(0.07),
        Background = background != null ? UiValue.Of(background) : UiValue.None<string>(),
        Children =
        [
            Row("music", () => state.Value.Music, MusicColor),
            Row("voice", () => state.Value.Voice, VoiceColor),
        ],
    };

    /// <summary>Une rangée de capsules alignées en bas, la hauteur de chacune suit son niveau.</summary>
    private static UiStack Row(string key, Func<int[]> levels, string color) => new()
    {
        Key = key,
        Direction = "horizontal",
        Align = "end",
        Fill = true,
        Gap = 0.018,
        Children = Enumerable.Range(0, MacroDeckLink.BarCount).Select(i => (UiElement)new UiModifier
        {
            Key = $"{key}-{i}",
            Fill = true,
            Frame = UiValue.From(() => new UiFrame
            {
                Height = UiLength.OfParent(MinBar + (1 - MinBar) * Math.Clamp(levels()[i], 0, 100) / 100.0),
            }),
            Child = new UiShape
            {
                Key = $"{key}-{i}-bar",
                Shape = "capsule",
                Color = color,
                // Pas de Fill ici : la forme est dessinée dans le cadre du modificateur, c'est lui qui remplit.
            },
        }).ToList(),
    };

    /// <summary>Aperçu dans le catalogue de widgets de Macro Deck.</summary>
    private static BarsSnapshot Sample()
    {
        var music = new int[MacroDeckLink.BarCount];
        var voice = new int[MacroDeckLink.BarCount];
        for (int i = 0; i < music.Length; i++)
        {
            music[i] = (int)(55 + 35 * Math.Sin(i * 0.7));
            voice[i] = i % 7 < 4 ? (int)(30 + 25 * Math.Sin(i * 1.3)) : 0;
        }
        return new BarsSnapshot(music, voice);
    }

    private static JsonElement? Attr(UiSurface surface, string name) =>
        surface.Attributes != null && surface.Attributes.TryGetValue(name, out var v) ? v : null;

    private sealed class Session : IUiSession
    {
        private readonly UiView _view;
        private readonly Action? _onDispose;
        private readonly EventHandler _onChanged;
        private readonly EventHandler<UiHandlerFaultEventArgs> _onFaulted;

        public event EventHandler? Changed;
        public event EventHandler<UiSessionFaultedEventArgs>? Faulted;

        public Session(UiView view, Action? onDispose)
        {
            _view = view;
            _onDispose = onDispose;
            _onChanged = (_, _) => Changed?.Invoke(this, EventArgs.Empty);
            _onFaulted = (_, f) => Faulted?.Invoke(this, new UiSessionFaultedEventArgs(f.Exception.Message, f.Exception));
            _view.Changed += _onChanged;
            _view.HandlerFaulted += _onFaulted;
        }

        public UiTree BuildTree() => _view.Tree;
        public IReadOnlyList<UiPatch> DrainPatches() => _view.DrainPatches();
        public void Dispatch(UiEvent uiEvent) => _view.Dispatch(uiEvent);

        public ValueTask DisposeAsync()
        {
            _view.Changed -= _onChanged;
            _view.HandlerFaulted -= _onFaulted;
            _onDispose?.Invoke();
            _view.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
