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
1. **Périphérique d'entrée** : celui affiché en vert en bas de la fenêtre de SpotiMic
   (en général `CABLE Output (VB-Audio Virtual Cable)`).
2. **Suppression du bruit (Krisp)** : désactivée — sinon la musique est supprimée.
   SpotiMic a son propre anti-bruits, appliqué à ta voix seulement.
3. **Contrôle automatique du gain** et **annulation d'écho** : désactivés.
4. **Sensibilité d'entrée** : décoche « déterminer automatiquement » et baisse le seuil,
   sinon la musique se coupe entre deux phrases. (En Push-to-talk, la musique ne passe que quand tu appuies.)

## Utilisation
- **Ctrl+Alt+M** (partout, même en jeu), le gros bouton, ou **clic gauche sur l'icône** près de l'horloge.
- Toggle OFF : seule ta voix passe. Toggle ON : voix + Spotify.
- Fermer la fenêtre la réduit dans la barre des tâches ; « Quitter » via clic droit sur l'icône.
- Tu continues d'entendre Spotify normalement dans ton casque ; les voix Discord et le son des jeux ne sont **pas** envoyés.

## Ta voix
- **Gain automatique** : remonte et stabilise ta voix (cible -18 dBFS).
- **Anti-bruits (IA)** : [RNNoise](https://github.com/xiph/rnnoise) + porte vocale qui ne s'ouvre que sur une voix
  (détection de voix RNNoise **et** son périodique) → coupe mâchage, clics, clavier entre tes phrases.
  Le curseur « Sévérité » règle l'exigence ; +40 ms de latence.
- **Porte de bruit** : coupe sous un seuil de volume.

## Réglages
`settings.json` à côté de l'exe (créé automatiquement) : volumes, périphériques, options de voix,
`"Hotkey": "Ctrl+Alt+M"` (ex. `"Ctrl+Shift+F9"`, relancer l'app après modification).

## Tests
```
dotnet run --project SpotiMicTests            # tests hors ligne (porte, gain auto, anti-bruits)
dotnet run --project SpotiMicTests -- live 5  # mesure ce qui arrive sur CABLE Output
dotnet run --project SpotiMicTests -- mic 8   # écoute le micro + le câble et analyse l'anti-bruits
```

Dépendances : NAudio 3.3.0, YellowDogMan.RRNoise.NET 0.1.9 (fournit `rnnoise.dll`).
