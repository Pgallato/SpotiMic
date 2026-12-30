<img src="docs/icon.png" alt="Logo de SpotiMic" width="96" height="96">

# SpotiMic

![Windows 10 2004+ et 11](https://img.shields.io/badge/Windows-10%202004%2B%20%7C%2011-0078D4)
![.NET 11](https://img.shields.io/badge/.NET-11-512BD4)

SpotiMic est une application Windows qui mélange le son de Spotify, ou d'une autre application au choix, à la voix du microphone et envoie le résultat à Discord par un câble audio virtuel. Un raccourci clavier global active ou coupe la musique.

Seul le son de l'application choisie est capté : les jeux, les notifications et les voix des autres participants ne sont pas transmis. L'application reste audible normalement sur la sortie audio habituelle.

## Sommaire

- [Fonctionnalités](#fonctionnalités)
- [Prérequis](#prérequis)
- [Installation](#installation)
- [Configuration de Discord](#configuration-de-discord)
- [Utilisation](#utilisation)
- [Configuration](#configuration)
- [Macro Deck](#macro-deck)
- [Fonctionnement](#fonctionnement)
- [Développement](#développement)
- [Contribuer](#contribuer)

## Fonctionnalités

- Activation de la musique par raccourci global, depuis la fenêtre ou depuis la zone de notification
- Choix de l'application source (Spotify par défaut)
- Suppression du bruit de fond avec RNNoise, appliquée uniquement à la voix
- Gain automatique et porte de bruit
- Affichage en direct du signal envoyé à Discord
- Écoute de contrôle du rendu final
- Retour automatique au micro par défaut lorsqu'il est rebranché
- Contrôle à distance avec Macro Deck

## Prérequis

- Windows 10 version 2004 ou ultérieure, ou Windows 11 (64 bits)
- [VB-Audio Virtual Cable](https://vb-audio.com/Cable/), câble audio virtuel gratuit

## Installation

1. Télécharger `SpotiMic-Setup-<version>.exe` depuis la page [Releases](https://github.com/Pgallato/SpotiMic/releases/latest).
2. Lancer le fichier et suivre les étapes. Les droits administrateur ne sont pas nécessaires.
3. Si VB-Audio Virtual Cable n'est pas détecté, l'installateur propose d'ouvrir sa page de téléchargement. L'installer, puis redémarrer Windows.
4. Lancer SpotiMic, puis [configurer Discord](#configuration-de-discord).

L'installateur n'est pas signé numériquement. Si Windows SmartScreen affiche un avertissement, choisir **Informations complémentaires**, puis **Exécuter quand même**.

Pour mettre à jour SpotiMic, lancer le nouvel installateur : les réglages sont conservés. La désinstallation se fait depuis **Paramètres > Applications** de Windows.

## Configuration de Discord

Ces réglages se font une seule fois, dans **Paramètres > Voix et vidéo**.

| Paramètre | Valeur |
|---|---|
| Périphérique d'entrée | Nom affiché dans l'onglet **Discord** de SpotiMic, en général `CABLE Output (VB-Audio Virtual Cable)` |
| Suppression du bruit (Krisp) | Désactivée, sinon la musique est filtrée |
| Annulation d'écho | Désactivée |
| Contrôle automatique du gain | Désactivé |
| Sensibilité d'entrée | Manuelle, avec un seuil bas, sinon la musique se coupe entre les phrases |

En mode Push-to-talk, la musique n'est transmise que lorsque la touche est enfoncée.

## Utilisation

| Action | Commande |
|---|---|
| Activer ou couper la musique | `Ctrl+Alt+M`, carte en haut de la fenêtre ou clic gauche sur l'icône de la zone de notification |
| Réduire l'application | Fermer la fenêtre |
| Afficher la fenêtre | Relancer `SpotiMic.exe` |
| Quitter | Clic droit sur l'icône, puis **Quitter** |

Lorsque la musique est coupée, seule la voix est transmise. La carte en haut de la fenêtre affiche la musique en vert et la voix en bleu lorsqu'elles sont envoyées à Discord, en gris sinon.

### Tester le micro

L'option **Tester le micro**, dans l'onglet **Micros**, diffuse sur la sortie audio de Windows le signal que Discord recevrait. Pendant le test, Discord ne reçoit que du silence. L'utilisation d'un casque est recommandée pour éviter l'effet Larsen.

L'option **Baisser Spotify pendant le test** (ou l'application source choisie) atténue sa lecture directe, afin de n'entendre que la version transmise. Le volume d'origine est rétabli à la fin du test, ou au lancement suivant en cas d'arrêt inattendu.

## Configuration

### Traitement de la voix

| Option | Effet |
|---|---|
| Gain automatique | Stabilise le niveau de la voix autour de -18 dBFS |
| Anti-bruits (IA) | Filtre le bruit avec RNNoise et ne laisse passer que la voix. Le curseur **Sévérité** règle le niveau d'exigence. Ajoute 40 ms de latence |
| Porte de bruit | Coupe le signal sous un seuil de volume |

### Micros

- **Micro par défaut** : micro repris automatiquement, en moins de 2 secondes, dès qu'il est branché. Un clic droit sur la liste permet d'oublier un ancien micro.
- **Utilisé maintenant** : micro actif. S'il est débranché, SpotiMic bascule sur le micro par défaut ou, à défaut, sur celui de Windows.

### Source du son

Par défaut, SpotiMic capte Spotify. Dans l'onglet **Réglages**, le paramètre avancé **Source du son** permet de choisir une autre application, par exemple un navigateur ou VLC.

- La liste contient les applications qui ont ouvert une sortie audio. Si une application n'apparaît pas, y lancer un son, puis rouvrir la liste.
- Un navigateur est capté en entier : le son de tous ses onglets est transmis.
- Discord n'est pas proposé, car les autres participants s'entendraient en écho.

### Réglages généraux

L'onglet **Réglages** permet de modifier le raccourci, de lancer SpotiMic avec Windows (en arrière-plan) et de rétablir les réglages par défaut. La réinitialisation conserve l'historique des micros, le lancement avec Windows et la liaison Macro Deck.

Les réglages sont enregistrés dans `settings.json`, à côté de l'exécutable.

## Macro Deck

SpotiMic peut être contrôlé depuis un téléphone ou une tablette avec [Macro Deck](https://macro-deck.app). À la première connexion, SpotiMic doit être approuvé dans la fenêtre de Macro Deck. Aucune extension supplémentaire n'est nécessaire.

- **Actions** : basculer, activer ou couper la musique
- **Widgets** : visualiseur, bouton musique et volume de la voix
- **Variables** : état et niveau de la musique et de la voix, volume de la voix

La liaison peut être désactivée dans l'onglet **Réglages**.

## Fonctionnement

```mermaid
flowchart LR
    S[Application source] --> MIX((Mixage))
    M[Microphone] --> N[Anti-bruits] --> G[Porte et gain] --> MIX
    MIX --> C[CABLE Input] --> D[CABLE Output] --> E[Discord]
```

Le son de l'application source est obtenu par la capture audio par processus de Windows, disponible depuis la version 2004 de Windows 10.

## Développement

Le dépôt contient deux projets : `SpotiMic` (l'application) et `SpotiMicTests` (les tests et outils de diagnostic). La compilation nécessite le SDK .NET 11.

```powershell
# Lancer l'application
dotnet run --project SpotiMic

# Tests hors ligne
dotnet run --project SpotiMicTests

# Mesurer pendant 5 secondes le signal reçu sur CABLE Output
dotnet run --project SpotiMicTests -- live 5

# Analyser pendant 8 secondes le micro et l'anti-bruits
dotnet run --project SpotiMicTests -- mic 8

# Lister les applications captables, puis mesurer le son capté dans l'une d'elles
dotnet run --project SpotiMicTests -- apps Spotify

# Vérifier l'inscription au démarrage de Windows
dotnet run --project SpotiMicTests -- startup
```

### Créer l'installateur

Nécessite le [SDK .NET 11](https://dotnet.microsoft.com/download/dotnet/11.0) et [Inno Setup 6](https://jrsoftware.org/isinfo.php). La version est lue dans `SpotiMic/MacroDeck/manifest.json`.

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

L'installateur est créé dans le dossier `dist`.

### Dépendances

- [NAudio](https://github.com/naudio/NAudio) pour l'audio
- [RNNoise](https://github.com/xiph/rnnoise) pour la suppression du bruit, via `YellowDogMan.RRNoise.NET`
- SDK [Macro Deck](https://macro-deck.app) pour le contrôle à distance

## Contribuer

Les bugs et suggestions peuvent être signalés dans les [issues](https://github.com/Pgallato/SpotiMic/issues). Les pull requests sont les bienvenues.

---

SpotiMic est un projet indépendant, non affilié à Spotify ni à Discord.
