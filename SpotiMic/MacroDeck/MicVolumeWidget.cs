using System.Text.Json;
using MacroDeck.Localization;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Resources;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using SpotiMic.UI;

namespace SpotiMic.MacroDeck;

/// <summary>
/// Widget « Ta voix » (fait pour une tuile 1×2) : le curseur « Ta voix » de la fenêtre SpotiMic (0-150 %),
/// avec à côté un vumètre segmenté qui montre ce que le micro reçoit — bleu quand ta voix passe vraiment
/// (porte et anti-bruits ouverts), gris sinon, comme la jauge sous la liste des micros.
/// </summary>
internal static class MicVolumeWidget
{
    public const string Id = "mic-volume";
    private const string DefaultBackground = "#1b1d22";
    private const string Voice = "#60a5fa", Idle = "#5a616e", PeakIdle = "#8e95a1", Track = "#2d313a";

    private const string Schema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "properties": {
            "backgroundColor": { "type": "string", "description": "Fond du widget, #rrggbb ou transparent." },
            "border": { "type": "object", "description": "Bordure dessinée par Macro Deck." }
          }
        }
        """;

    public static WidgetTypeDescriptor Descriptor { get; } =
        new(Id, LocalizedText.FromLiteral("Ta voix SpotiMic"),
            LocalizedText.FromLiteral("Volume de ta voix dans SpotiMic (0-150 %), avec le niveau que reçoit ton micro."),
            "{}", Schema, HasConfiguration: false, Metadata: null)
        {
            SupportsFlows = false,
            AppearanceProperties = [WidgetAppearanceProperty.BackgroundColor],
        };

    public static bool Matches(string widgetTypeAttribute) =>
        widgetTypeAttribute == Id || widgetTypeAttribute.EndsWith("::" + Id, StringComparison.Ordinal);

    private static readonly Lazy<byte[]> MicPng = new(() => GlyphImage.Render(Glyphs.Mic));

    public static async Task<IUiSession> CreateSessionAsync(UiSurface surface, MacroDeckLink link, CancellationToken ct)
    {
        UiResource? icon = null;
        if (link.UiResources is { } resources)
        {
            try { icon = await resources.RegisterAsync("spotimic-mic", MicPng.Value, "image/png", ct); } catch { }
        }
        string? background = Attr(surface, "data") is { ValueKind: JsonValueKind.Object } data
                             && data.TryGetProperty("backgroundColor", out var bg) && bg.ValueKind == JsonValueKind.String
            ? bg.GetString() : null;

        bool sample = Attr(surface, "sample") is { ValueKind: JsonValueKind.True };
        var state = new UiState<MicSnapshot>(sample ? new MicSnapshot(9, 11, true, 100) : link.Mic);
        var hold = new DragHold();
        var view = new UiView(surface, Build(state, hold, icon, background ?? DefaultBackground, sample ? null : link));
        if (sample) return new UiViewSession(view, null);

        void OnMic(MicSnapshot s)
        {
            // Pendant un glissement, garde la valeur du doigt tant que SpotiMic ne l'a pas encore appliquée
            if (hold.Volume is { } v && s.Volume != v && Environment.TickCount64 - hold.At < 1000) s = s with { Volume = v };
            else hold.Volume = null;
            try { state.Set(s); } catch { }
        }
        link.MicChanged += OnMic;
        return new UiViewSession(view, () => link.MicChanged -= OnMic);
    }

    /// <summary>Dernière valeur envoyée par le doigt (et quand), pour ne pas revenir en arrière pendant un glissement.</summary>
    internal sealed class DragHold
    {
        public int? Volume;
        public long At;
    }

    internal static UiStack Build(UiState<MicSnapshot> state, DragHold hold, UiResource? icon, string background, MacroDeckLink? link) => new()
    {
        Key = "spotimic-mic-volume",
        Direction = "vertical",
        Align = "center",
        Justify = "space-between",
        Fill = true,
        Gap = 0.05,
        Padding = UiSize.FromBasis(0.08),
        Background = UiValue.Of(background),
        Children =
        [
            // En-tête comme les curseurs Volume Mixer voisins : icône + nom, de la couleur du curseur
            new UiStack
            {
                Key = "header",
                Direction = "horizontal",
                Align = "center",
                Justify = "center",
                Gap = 0.03,
                Children =
                [
                    new UiImage
                    {
                        Key = "icon",
                        Source = icon != null ? UiValue.Of(icon) : UiValue.None<UiResource>(),
                        Size = UiSize.FromBasis(0.14), // sinon l'image s'affiche à sa taille d'origine
                        Tint = UiValue.Of(Voice),
                    },
                    new UiTextRun
                    {
                        Key = "label",
                        Text = UiText.From(() => "Ta voix"),
                        Size = UiSize.FromBasis(0.12),
                        Color = UiValue.Of(Voice),
                        MaxLines = 1,
                    },
                ],
            },
            new UiStack
            {
                Key = "body",
                Direction = "horizontal",
                Align = "stretch", // curseur et vumètre sur toute la hauteur
                Justify = "center",
                Fill = true,
                Gap = 0.12,
                Children =
                [
                    new UiSlider
                    {
                        Key = "slider",
                        MainSize = UiSize.FromBasis(0.26),
                        Thickness = UiSize.FromBasis(0.11),
                        Direction = "vertical",
                        Interaction = "relative",
                        LevelColor = Voice,
                        Step = 1.0 / MacroDeckLink.MicVolumeMax, // crans de 1 %
                        Level = UiValue.From(() => state.Value.Volume / (double)MacroDeckLink.MicVolumeMax),
                        Events =
                        [
                            // « adjust » : pendant le glissement (toutes les 100 ms) ; « change » : au lâcher
                            UiEventHandler.On(UiComponentEvents.Adjust, (UiEventData d) => Change(state, hold, link, d)),
                            UiEventHandler.On(UiComponentEvents.Change, (UiEventData d) => Change(state, hold, link, d)),
                        ],
                    },
                    Meter(state),
                ],
            },
            new UiTextRun
            {
                Key = "value",
                Text = UiText.From(() => $"{state.Value.Volume} %"),
                Size = UiSize.FromBasis(0.12),
                Color = UiValue.Of(Voice),
                Align = "center",
                MaxLines = 1,
            },
        ],
    };

    /// <summary>Vumètre vertical : segments en pastilles, le plus bas en premier allumé, crête qui retombe.</summary>
    private static UiStack Meter(UiState<MicSnapshot> state) => new()
    {
        Key = "meter",
        Direction = "vertical",
        MainSize = UiSize.FromBasis(0.14),
        Gap = 0.03,
        Children = Enumerable.Range(0, MacroDeckLink.MeterSegments).Reverse().Select(i => (UiElement)new UiShape
        {
            Key = $"seg-{i}",
            Shape = "capsule",
            Fill = true,
            Color = UiValue.From(() => SegmentColor(state.Value, i)),
        }).ToList(),
    };

    private static string SegmentColor(MicSnapshot s, int i) =>
        i < s.Lit ? (s.Active ? Voice : Idle)
        : i == s.Peak ? (s.Active ? Voice : PeakIdle)
        : Track;

    private static void Change(UiState<MicSnapshot> state, DragHold hold, MacroDeckLink? link, UiEventData data)
    {
        if (!data.TryGetDouble(out double v)) return;
        if (v > 1.0001) v /= 100; // au cas où le deck enverrait un pourcentage
        int volume = (int)Math.Round(Math.Clamp(v, 0, 1) * MacroDeckLink.MicVolumeMax);
        // Affiché tout de suite ; la valeur réelle revient par MicChanged.
        hold.Volume = volume;
        hold.At = Environment.TickCount64;
        try { state.Set(state.Value with { Volume = volume }); } catch { }
        if (link != null) _ = link.SetMicVolumeAsync(volume);
    }

    private static JsonElement? Attr(UiSurface surface, string name) =>
        surface.Attributes != null && surface.Attributes.TryGetValue(name, out var v) ? v : null;
}
