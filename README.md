# SpotiMic

Envoie la musique de Spotify dans ton micro Discord (mixée avec ta voix), avec un toggle.

```
Spotify (seulement ce processus) ────────────────────────────┐
                                                             ├─► CABLE Input ──► (Discord écoute "CABLE Output")
Ton micro ─► anti-bruits (RNNoise) ─► porte + gain auto ─────┘
```

## Prérequis
- Windows 10 2004+ / Windows 11 (capture audio par processus)
- [VB-Audio Virtual Cable](https://vb-audio.com/Cable/) installé
- Pour compiler : .NET 11 SDK

## Compiler et installer
```
dotnet publish SpotiMic -c Release -r win-x64 --self-contained true -o publish
```
Le dossier `publish` est autonome (.NET inclus) : copie-le où tu veux (ex. `%LOCALAPPDATA%\Programs\SpotiMic`)
et lance `SpotiMic.exe`.

## Réglages Discord (une seule fois)
Paramètres → Voix et vidéo :
1. **Périphérique d'entrée** : celui affiché dans l'onglet **Discord** de SpotiMic (bouton Copier)
   (en général `CABLE Output (VB-Audio Virtual Cable)`).
2. **Suppression du bruit (Krisp)** : désactivée — sinon la musique est supprimée.
   SpotiMic a son propre anti-bruits, appliqué à ta voix seulement.
3. **Contrôle automatique du gain** et **annulation d'écho** : désactivés.
4. **Sensibilité d'entrée** : décoche « déterminer automatiquement » et baisse le seuil,
   sinon la musique se coupe entre deux phrases. (En Push-to-talk, la musique ne passe que quand tu appuies.)

## Utilisation
- **Ctrl+Alt+M** (partout, même en jeu ; modifiable dans l'onglet **Réglages**), le gros bouton rond (ou n'importe où sur la carte du haut), ou **clic gauche sur l'icône** près de l'horloge.
- La carte du haut montre en direct ce que Discord reçoit : musique en haut (verte si envoyée), voix en bas (bleue si elle passe), gris sinon.
- Toggle OFF : seule ta voix passe. Toggle ON : voix + Spotify.
- Fermer la fenêtre la réduit dans la barre des tâches ; « Quitter » via clic droit sur l'icône.
- Tu continues d'entendre Spotify normalement dans ton casque ; les voix Discord et le son des jeux ne sont **pas** envoyés.
- **Lancer avec Windows** (interrupteur dans l'onglet Réglages, ou clic droit sur l'icône) : SpotiMic démarre en fond,
  sans fenêtre, juste l'icône près de l'horloge. Relancer l'app (menu Démarrer, recherche) réaffiche sa fenêtre.

## Micros
- **Micro par défaut** : choisi parmi tous les micros déjà utilisés par l'app (même débranchés), ou « Micro de Windows ».
  Dès qu'il est branché (casque rallumé, dongle remis, PC redémarré), SpotiMic y revient tout seul en moins de 2 s
  et affiche une notification. Clic droit sur la liste → « Oublier » un ancien micro.
- **Utilisé maintenant** : les micros branchés, avec un vumètre (bleu quand ta voix passe vraiment).
  Si le micro utilisé disparaît, l'app bascule sur le micro par défaut, sinon sur celui de Windows.
- **Tester le micro** (interrupteur en bas de l'onglet Micros) : tu entends dans la sortie audio de Windows
  exactement ce que Discord recevrait : ta voix (après anti-bruits, porte, gain et volume) + la musique si elle est activée.
  Pendant le test, Discord ne t'entend plus : le câble ne reçoit que du silence.
  Mets un casque, sinon ça larsenne. Toujours coupé au lancement et quand on ferme la fenêtre.
  - **Baisser le vrai Spotify pendant le test** (sous-option, mémorisée) : pour n'entendre que la musique telle que Discord
    la reçoit, sans le vrai Spotify par-dessus. Spotify est baissé de 60 dB dans le mélangeur de volume Windows et SpotiMic
    remonte d'autant ce qu'il capte (le couper ne marche pas : la capture par processus le perdrait aussi).
    Le volume est remis à la fin du test, et au prochain lancement si SpotiMic s'est arrêté brutalement.
- Le câble virtuel est choisi automatiquement ; le nom à mettre dans Discord est affiché dans l'onglet Discord.

## Ta voix
- **Gain automatique** : remonte et stabilise ta voix (cible -18 dBFS).
- **Anti-bruits (IA)** : [RNNoise](https://github.com/xiph/rnnoise) + porte vocale qui ne s'ouvre que sur une voix
  (détection de voix RNNoise **et** son périodique) → coupe mâchage, clics, clavier entre tes phrases.
  Le curseur « Sévérité » règle l'exigence ; +40 ms de latence.
- **Porte de bruit** : coupe sous un seuil de volume.

## Réglages
`settings.json` à côté de l'exe (créé automatiquement) : volumes, micros (par défaut + historique), options de voix,
`"Hotkey"` (raccourci, plus simple à changer dans l'onglet **Réglages** : clic sur le champ puis la combinaison ;
Échap annule, Suppr retire le raccourci ; une lettre seule ou Maj+lettre est refusée pour ne pas bloquer la frappe).

**Réglages par défaut** (onglet Réglages, bouton « Réinitialiser » puis « Confirmer ») : remet les volumes,
les options de ta voix, le raccourci (Ctrl+Alt+M) et le micro par défaut (celui de Windows).
L'historique des micros et « Lancer avec Windows » sont conservés.

## Tests
```
dotnet run --project SpotiMicTests            # tests hors ligne (porte, gain auto, anti-bruits, choix du micro, raccourci)
dotnet run --project SpotiMicTests -- live 5  # mesure ce qui arrive sur CABLE Output
dotnet run --project SpotiMicTests -- mic 8   # écoute le micro + le câble et analyse l'anti-bruits
dotnet run --project SpotiMicTests -- startup # inscription au démarrage (entrée de test, supprimée ensuite)
```

Dépendances : NAudio 3.3.0, YellowDogMan.RRNoise.NET 0.1.9 (fournit `rnnoise.dll`).
