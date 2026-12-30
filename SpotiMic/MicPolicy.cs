namespace SpotiMic;

/// <summary>
/// Règle de choix du micro, sans aucun accès audio (testable) :
///  1. le micro par défaut vient d'apparaître (casque rallumé, dongle rebranché, PC redémarré…) → on y passe ;
///  2. le micro utilisé a disparu → micro par défaut, sinon celui de Windows ;
///  3. sinon on ne touche à rien (un choix manuel est respecté).
/// </summary>
public static class MicPolicy
{
    /// <param name="connected">Micros branchés (hors câble virtuel).</param>
    /// <param name="defaultId">Micro par défaut choisi ; "" = celui de Windows.</param>
    /// <param name="windowsDefault">Micro par défaut de Windows en ce moment (hors câble), ou null.</param>
    /// <param name="current">Micro utilisé jusqu'ici.</param>
    /// <param name="lastTarget">Cible « par défaut » vue au contrôle précédent (null au démarrage).</param>
    /// <param name="firstCheck">Premier contrôle depuis le lancement (pas de notification).</param>
    public static Decision Decide(IReadOnlySet<string> connected, string defaultId, string? windowsDefault,
                                  string? current, string? lastTarget, bool firstCheck)
    {
        string? target = defaultId == "" ? windowsDefault : connected.Contains(defaultId) ? defaultId : null;
        bool reconnected = false;

        if (target != null && target != lastTarget)
        {
            reconnected = !firstCheck && current != target;
            current = target;
        }
        if (string.IsNullOrEmpty(current) || !connected.Contains(current))
            current = target ?? windowsDefault ?? connected.FirstOrDefault();

        return new Decision(current, target, reconnected);
    }

    /// <summary>
    /// Faut-il relancer le moteur ? Comparer les identifiants ne suffit pas : un casque qui décroche puis revient garde
    /// le même, alors que sa capture est morte (<paramref name="healthy"/> = false).
    /// </summary>
    public static bool NeedsRestart(string? mic, string? output, string? engineMic, string? engineOutput, bool healthy) =>
        mic != null && output != null && (!healthy || mic != engineMic || output != engineOutput);

    /// <param name="Mic">Micro à utiliser (null = aucun micro branché).</param>
    /// <param name="Target">Nouvelle cible « par défaut » à mémoriser pour le prochain contrôle.</param>
    /// <param name="Reconnected">True si on vient de rebasculer sur le micro par défaut (→ notification).</param>
    public readonly record struct Decision(string? Mic, string? Target, bool Reconnected);
}
