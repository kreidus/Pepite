# Pépite

**Pépite** est une application Windows de fonds d'écran animés. Elle affiche une vidéo, un GIF, une vidéo YouTube, une page web ou une scène animée derrière les icônes du bureau.

![Fenêtre principale de Pépite : les onglets en haut, la bibliothèque en grille avec ses vignettes, et à droite l'aperçu et les options de la scène Particules](docs/captures/fenetre-principale.png)

## Télécharger

Télécharge **Pepite.exe** depuis la [dernière version](https://github.com/thomas-jarry/Pepite/releases/latest), puis lance-le. Aucune installation n'est nécessaire, mais le [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) doit être présent sur le PC. Voir les [prérequis](#prérequis).

Le fichier n'est pas signé numériquement : au premier lancement, Windows SmartScreen peut afficher un avertissement. Clique alors sur **Informations complémentaires**, puis sur **Exécuter quand même**.

## Soutenir le projet

Pépite est gratuit. S'il te plaît et que tu veux encourager son développement, tu peux faire un don sur PayPal :

[![Faire un don avec PayPal](https://img.shields.io/badge/Faire%20un%20don-PayPal-0070ba?logo=paypal&logoColor=white)](https://paypal.me/kreidus)

Merci !

## Scènes intégrées

| Particules | Aurore |
| --- | --- |
| ![Scène Particules](docs/captures/scene-particules.png) | ![Scène Aurore](docs/captures/scene-aurore.png) |
| **Étoiles** | **Spectre audio** |
| ![Scène Étoiles](docs/captures/scene-etoiles.png) | ![Scène Spectre audio](docs/captures/scene-spectre.png) |

## Fonctionnalités

- **Une bibliothèque de fonds** en grille, avec une vignette par fond, une recherche, des filtres par type, des favoris et un tri (récents, nom, type). On y ajoute des fichiers, des liens ou des scènes par le bouton « Ajouter » ou en glissant-déposant. Les fonds prédéfinis (les scènes intégrées) y sont toujours proposés.
  - Vidéos : `.mp4`, `.m4v`, `.mov`, `.wmv`, `.avi`, `.mkv`, `.webm`
  - Images et GIF : `.gif`, `.jpg`, `.jpeg`, `.png`, `.bmp`, `.tif`, `.tiff`
  - Pages web : un fichier `.html` ou n'importe quelle adresse `https://…`
  - Vidéos et playlists **YouTube**, avec la connexion à son compte YouTube et une qualité maximale au choix (720p, 1080p, 1440p ou Max)
  - Applications `.exe`
- **Des scènes animées intégrées** dont les couleurs, la vitesse et la densité se règlent :
  - **Particules** : des points reliés qui fuient la souris et battent au rythme des basses
  - **Aurore** : des voiles lumineux qui ondulent avec la souris et la musique
  - **Étoiles** : un voyage dans les étoiles qui accélère avec les basses
  - **Spectre audio** : un visualiseur de la musique qui joue sur le PC
- **Des playlists** qui changent de fond à intervalle régulier, dans l'ordre ou au hasard.
- **Plusieurs écrans** : le même fond partout, ou un fond différent par écran.
- **Un fond par bureau virtuel** (Windows+Tab) : chaque bureau peut garder ses propres fonds, ou utiliser les fonds communs. Les fonds du bureau quitté restent prêts quelques secondes, pour des allers-retours instantanés.
- **Des fonds interactifs** : les scènes et pages web réagissent à la souris sur le bureau vide et au son du PC.
- **Une pause automatique** quand un jeu ou une application passe en plein écran, et quand des fenêtres recouvrent tout le bureau d'un écran.
- **Des mises à jour automatiques** (si tu les acceptes au premier lancement) : Pépite installe les nouvelles versions publiées sur GitHub.
- **Un lancement avec Windows**, l'application restant dans la zone de notification.
- Un ajustement de l'image au choix (Remplir, Ajuster ou Étirer) et un réglage du volume.
- **Une fenêtre en quatre onglets** : *Bibliothèque* pour choisir et appliquer un fond, *Écrans* pour voir ce qu'affiche chaque écran et chaque bureau virtuel, *Playlists* et *Réglages*. Une barre « En cours » montre en permanence ce qui tourne sur chaque écran.

## Prérequis

- Windows 10 ou 11
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) pour lancer l'application
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/), déjà présent sur la plupart des PC Windows récents
- Le [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), uniquement pour compiler le projet

## Compiler

Depuis la racine du dépôt :

```powershell
dotnet publish Pepite\Pepite.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o Pepite-build
```

Cette commande produit un exécutable unique, `Pepite-build\Pepite.exe`. Le dossier `Pepite-build` n'est pas publié sur GitHub.

Pour lancer l'application directement en mode développement :

```powershell
dotnet run --project Pepite\Pepite.csproj
```

### Compilation automatique

[![Compilation](https://github.com/thomas-jarry/Pepite/actions/workflows/build.yml/badge.svg)](https://github.com/thomas-jarry/Pepite/actions/workflows/build.yml)

GitHub Actions compile Pépite à chaque envoi sur `main` et pour chaque proposition de modification. Le `.exe` obtenu se télécharge depuis l'onglet **Actions**, dans la section *Artifacts* de chaque compilation.

Pour publier une nouvelle version :

```powershell
git tag v1.2.0
git push origin v1.2.0
```

GitHub compile alors cette version et crée une **release en brouillon** avec `Pepite.exe`, `LICENSE` et `THIRD-PARTY-NOTICES.txt`. Il reste à relire les notes de version dans l'onglet **Releases**, puis à cliquer sur **Publish release**.

## Où sont les données

| Contenu | Emplacement |
| --- | --- |
| Réglages, bibliothèque et playlists | `%APPDATA%\Pepite\settings.json` |
| Scènes et script web, extraits au démarrage | `%LOCALAPPDATA%\Pepite\web` |
| Vignettes de la bibliothèque | `%LOCALAPPDATA%\Pepite\thumbs` |

Le lancement avec Windows ajoute une entrée `Pepite` dans `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Elle est retirée quand on décoche l'option.

## Structure du projet

```
Pepite/
├── App.xaml, App.xaml.cs        Démarrage, thème, icône dans la zone de notification
├── MainWindow.xaml(.cs)         Fenêtre principale : onglets, bibliothèque, écrans, playlists, réglages
├── Dialogs.cs                   Fenêtres d'ajout et de modification (scènes, playlists, liens)
├── SignInWindow.cs              Connexion au compte YouTube
├── WallpaperManager.cs          Gère les fonds sur chaque écran, les playlists et les pauses
├── WallpaperWindow.cs           Fenêtre de fond placée derrière les icônes du bureau
├── DesktopHost.cs, Native.cs    Accès au bureau Windows (API Win32)
├── Media.cs                     Types de fonds, scènes intégrées, playlists
├── YouTube.cs                   Lecteur et liens YouTube
├── Audio.cs                     Capture du son du PC pour les fonds qui réagissent à la musique
├── Mouse.cs                     Transmet la souris aux fonds interactifs
├── DesktopCoverage.cs           Repère les écrans dont le bureau est entièrement caché
├── VirtualDesktops.cs           Bureaux virtuels de Windows : bureau actif, changement de bureau
├── Updater.cs                   Mises à jour depuis les releases GitHub
├── Settings.cs                  Sauvegarde des réglages
├── Thumbnails.cs                Vignettes de la bibliothèque (cache sur le disque)
├── Assets/                      Icône de l'application et vignettes des scènes intégrées
└── web/                         Scènes animées (HTML/JS), intégrées à l'exécutable
```

Bibliothèques utilisées : [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) pour les pages web et YouTube, et [NAudio.Wasapi](https://www.nuget.org/packages/NAudio.Wasapi) pour la capture audio. Leurs licences sont reproduites dans [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

## Code signing policy

*Politique de signature du code.*

Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- **Committers and reviewers:** [thomas-jarry](https://github.com/thomas-jarry)
- **Approvers:** [thomas-jarry](https://github.com/thomas-jarry)

Seuls les fichiers compilés automatiquement par [GitHub Actions](https://github.com/thomas-jarry/Pepite/actions/workflows/build.yml) à partir du code de ce dépôt sont signés, et chaque signature est approuvée manuellement.

## Privacy policy

*Confidentialité.*

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

Pépite ne collecte aucune donnée. Il se connecte uniquement aux adresses que tu ajoutes toi-même, comme des pages web ou des vidéos YouTube. Pour les vidéos YouTube, c'est la [politique de confidentialité de Google](https://policies.google.com/privacy) qui s'applique ; Pépite télécharge aussi leur miniature depuis YouTube pour l'afficher dans la bibliothèque. Les réglages restent sur ton PC.

Si tu acceptes les mises à jour automatiques (la question est posée au premier lancement, et l'option se change dans les réglages), Pépite interroge de temps en temps l'API publique de GitHub pour connaître la dernière version, puis télécharge `Pepite.exe` depuis GitHub quand il y en a une nouvelle. Ces demandes ne contiennent que le numéro de version de Pépite. Le menu de l'icône et l'onglet *Réglages* proposent aussi **Rechercher une mise à jour** à la demande.

## Licence

Pépite est distribué sous [licence MIT](LICENSE). Tu peux utiliser, modifier et redistribuer le code librement, à condition de conserver la mention de copyright et le texte de la licence. Le logiciel est fourni tel quel, sans garantie.
