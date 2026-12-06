using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Runtime;

namespace SpotiMic.MacroDeck;

/// <summary>Session Macro Deck autour d'une <see cref="UiView"/> (partagée par les widgets SpotiMic).</summary>
internal sealed class UiViewSession : IUiSession
{
    private readonly UiView _view;
    private readonly Action? _onDispose;
    private readonly EventHandler _onChanged;
    private readonly EventHandler<global::MacroDeck.Ui.Runtime.UiHandlerFaultEventArgs> _onFaulted;

    public event EventHandler? Changed;
    public event EventHandler<UiSessionFaultedEventArgs>? Faulted;

    public UiViewSession(UiView view, Action? onDispose)
    {
        _view = view;
        _onDispose = onDispose;
        _onChanged = (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        _onFaulted = (_, f) => Faulted?.Invoke(this, new UiSessionFaultedEventArgs(f.Exception.Message, f.Exception));
        _view.Changed += _onChanged;
        _view.HandlerFaulted += _onFaulted;
    }

    public global::MacroDeck.Ui.Model.Nodes.UiTree BuildTree() => _view.Tree;
    public IReadOnlyList<global::MacroDeck.Ui.Model.Patches.UiPatch> DrainPatches() => _view.DrainPatches();
    public void Dispatch(global::MacroDeck.Ui.Model.Events.UiEvent uiEvent) => _view.Dispatch(uiEvent);

    public ValueTask DisposeAsync()
    {
        _view.Changed -= _onChanged;
        _view.HandlerFaulted -= _onFaulted;
        _onDispose?.Invoke();
        _view.Dispose();
        return ValueTask.CompletedTask;
    }
}
