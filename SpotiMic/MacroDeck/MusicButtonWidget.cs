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
/// Widget « Bouton musique » : le même bouton rond que dans la fenêtre SpotiMic — disque vert avec la
/// note sombre et un anneau fin quand la musique passe dans le micro, disque gris quand elle est coupée.
/// Un appui active ou coupe la musique.
/// </summary>
internal static class MusicButtonWidget
{
    public const string Id = "music-button";
    private const string Accent = "#1ed760", AccentRing = "#1ed76059", Raised = "#1e2127", Track = "#2d313a",
                         NoteOn = "#0d0e11", NoteOff = "#8e95a1",
                         Hidden = "#00000000";

    private const string Schema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "properties": {
            "backgroundColor": { "type": "string", "description": "Fond du widget, #rrggbb ou transparent. Absent : la tuile du deck." }
          }
        }
        """;

    public static WidgetTypeDescriptor Descriptor { get; } =
        new(Id, LocalizedText.FromLiteral("Bouton musique SpotiMic"),
            LocalizedText.FromLiteral("Active ou coupe la musique envoyée à Discord ; vert quand elle passe, gris sinon."),
            "{}", Schema, HasConfiguration: false, Metadata: null)
        {
            SupportsFlows = false,
            AppearanceProperties = [WidgetAppearanceProperty.BackgroundColor],
        };

    public static bool Matches(string widgetTypeAttribute) =>
        widgetTypeAttribute == Id || widgetTypeAttribute.EndsWith("::" + Id, StringComparison.Ordinal);

    private static readonly Lazy<byte[]> NotePng = new(() => GlyphImage.Render(Glyphs.Music));

    public static async Task<IUiSession> CreateSessionAsync(UiSurface surface, MacroDeckLink link, CancellationToken ct)
    {
        UiResource? note = null;
        if (link.UiResources is { } resources)
        {
            try { note = await resources.RegisterAsync("spotimic-note", NotePng.Value, "image/png", ct); } catch { }
        }
        string? background = Attr(surface, "data") is { ValueKind: JsonValueKind.Object } data
                             && data.TryGetProperty("backgroundColor", out var bg) && bg.ValueKind == JsonValueKind.String
            ? bg.GetString() : null;

        bool sample = Attr(surface, "sample") is { ValueKind: JsonValueKind.True };
        var on = new UiState<bool>(sample || link.Current.MusicOn);
        var view = new UiView(surface, Build(on, note, background, sample ? null : link));
        if (sample) return new UiViewSession(view, null);

        void OnMusic(bool value) => on.Set(value);
        link.MusicOnChanged += OnMusic;
        return new UiViewSession(view, () => link.MusicOnChanged -= OnMusic);
    }

    private static UiStack Build(UiState<bool> on, UiResource? note, string? background, MacroDeckLink? link) => new()
    {
        Key = "spotimic-music-button",
        Direction = "vertical",
        Justify = "center",
        Align = "center",
        Fill = true,
        Background = background != null ? UiValue.Of(background) : UiValue.None<string>(),
        Children =
        [
            // Anneau fin (visible seulement quand la musique passe), un peu écarté du disque
            new UiModifier
            {
                Key = "ring",
                // Cadre carré : sans lui le bouton s'étire en ovale sur toute la largeur de la tuile
                Frame = UiValue.Of(new UiFrame { Height = UiLength.OfParent(0.88), AspectRatio = 1 }),
                Radius = UiSize.FromBasis(1),
                Padding = UiSize.FromBasis(0.04),
                BorderWidth = UiSize.FromBasis(0.012),
                BorderColor = UiValue.From(() => on.Value ? AccentRing : Hidden), // « transparent » n'est pas accepté : dessiné en blanc
                Events = [UiEventHandler.On(UiComponentEvents.Press, () =>
                {
                    // Bascule tout de suite à l'écran ; l'état réel revient par MusicOnChanged.
                    bool target = !on.Value;
                    on.Set(target);
                    if (link != null) _ = link.SetMusicAsync(target);
                })],
                Child = new UiModifier
                {
                    Key = "disc",
                    Radius = UiSize.FromBasis(1),
                    BorderWidth = UiSize.FromBasis(0.008),
                    BorderColor = UiValue.From(() => on.Value ? Accent : Track),
                    Background = UiBackgroundValue.From(() => UiBackground.Solid(on.Value ? Accent : Raised)),
                    Child = new UiImage
                    {
                        Key = "note",
                        Source = note != null ? UiValue.Of(note) : UiValue.None<UiResource>(),
                        Size = UiSize.FromBasis(0.4),
                        Tint = UiValue.From(() => on.Value ? NoteOn : NoteOff),
                    },
                },
            },
        ],
    };

    private static JsonElement? Attr(UiSurface surface, string name) =>
        surface.Attributes != null && surface.Attributes.TryGetValue(name, out var v) ? v : null;
}
