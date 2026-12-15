# BgWatch

*[English below](#english)*

<p>
  <!-- Mode sombre de GitHub : logo au « plus » blanc. Partout ailleurs (mode clair, VS Code, mobile…) : le badge
       sur fond blanc, lisible sur tous les fonds et identique au logo sur fond clair. -->
  <a href="https://www.altplus.dev/">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="assets/altplus-logo-dark.png">
      <img src="assets/altplus-logo-badge.png" alt="altplus" height="40">
    </picture>
  </a>
  <br><sub>Développé par <a href="https://www.altplus.dev/"><b>altplus</b></a> · Developed by <a href="https://www.altplus.dev/"><b>altplus</b></a></sub>
</p>

Petite appli de la barre des tâches Windows qui montre **ce qui tourne dans vos terminaux et dans Claude Code** : la commande, depuis combien de temps, et **l'avancement** (pourcentage, vitesse, temps restant) quand la commande l'affiche.

## Installer

1. Téléchargez `BgWatch-Setup-x.y.z.exe` depuis la page [Releases](../../releases/latest).
2. Lancez-le. Windows peut afficher « Windows a protégé votre ordinateur » (l'installateur n'est pas signé) : **Informations complémentaires → Exécuter quand même**.
3. Au premier lancement, un écran d'accueil montre où trouver l'icône et vous laisse choisir vos options.

Pas de droits administrateur, rien d'autre à installer (.NET est inclus). Windows 10 ou 11, 64 bits.

## Utilisation

- **Clic gauche** sur l'icône près de l'horloge : le panneau des tâches en cours.
- **Ctrl+Alt+B** : ouvre ou ferme le panneau depuis n'importe où.
- **Roue dentée** dans le panneau (ou clic droit sur l'icône → **Réglages…**) : la fenêtre de réglages, par rubriques (Suivi, Notifications, Panneau, Système). Thème clair, sombre ou comme Windows ; seuil des notifications ; durée d'affichage des tâches terminées ; historique conservé 1, 7 ou 30 jours.
- **Clic droit sur une tâche** : copier la ligne de commande ou arrêter le processus.
- **Clic droit sur une tâche en cours → Me prévenir quand elle se termine** : une notification à coup sûr pour celle-là.
- Une notification signale aussi la fin des tâches de plus de 30 secondes (pas celles de Claude, ni les arrêts volontaires).
- **Historique** (en bas du panneau) : les tâches terminées, conservées d'un démarrage à l'autre (7 jours par défaut), avec durée, résultat et dernière ligne en cas d'échec.
- **Étiquettes explicites** : chaque tâche reconnue dit ce qu'elle fait et sur quoi (« Installation de torch », « Téléchargement du dépôt BgWatch », « Compilation de l'APK Android de mon-appli (release) »), avec la commande exacte juste en dessous. Une commande inconnue garde simplement son nom.
- **git, Docker, Flutter** : un pourcentage global qui ne recule pas pour `git clone`, la moyenne de toutes les couches pour `docker pull`, l'étape en cours puis le fichier produit pour `flutter build`.
- **Serveurs de développement** (`npm run dev`, `python -m http.server`…) : leur adresse s'affiche au lieu d'une barre qui tourne sans fin.
- **Estimation** : une commande qui n'affiche pas d'avancement (un build, par exemple) est estimée d'après la durée de ses exécutions précédentes, affichée « ≈ 60 % ».

## Ce que BgWatch lit

Pour trouver les pourcentages, BgWatch lit le texte affiché dans vos consoles (PowerShell, cmd, bash) et la sortie des commandes lancées par Claude Code (`%TEMP%\claude\…\*.output`). Tout reste sur votre PC et rien n'est envoyé. Sont enregistrés, dans `%USERPROFILE%\.bgwatch` : les réglages ; la durée des commandes (`durations.json`, noms courts comme « flutter build apk », sans arguments ni chemins), pour les estimations ; et l'historique des tâches terminées (`history.json`), **avec leur ligne de commande complète et leurs dernières lignes**, 7 jours par défaut. Les mots de passe et jetons reconnus (`--password x`, `TOKEN=x`, `Authorization: …`, `https://nom:secret@…`, jetons GitHub, OpenAI, AWS…) sont remplacés par `••••` avant l'affichage et l'enregistrement ; un secret passé sans rien qui l'annonce ne peut pas être reconnu. Clic droit sur l'historique pour l'effacer. Les seules connexions réseau vont à GitHub : recherche de la dernière version et téléchargement de l'installateur.

### Titres précis pour Claude (optionnel)

Clic droit → **Titres précis pour Claude (hook)…** ajoute un [hook](https://code.claude.com/docs/en/hooks) à vos réglages Claude Code (`~/.claude/settings.json`, avec une copie de sauvegarde). BgWatch le propose une fois, si Claude Code est installé. Avant chaque commande, Claude transmet alors à BgWatch :

- la **description** de la commande : « Compiler l'installateur » au lieu de « Commande PowerShell de Claude » ;
- le **projet** dans lequel Claude travaille (« Claude · mon-projet ») ;
- de quoi suivre les **tâches de fond bash** de Claude, même quand leur shell a déjà quitté.

Le hook tourne en arrière-plan et ne ralentit pas Claude ; il n'écrit rien quand BgWatch est fermé. Le même menu le retire, et la désinstallation de BgWatch le retire aussi.

## Mises à jour

BgWatch vérifie une fois par jour la dernière [Release](../../releases). Il télécharge l'installateur, vérifie son empreinte SHA-256, l'installe en silence et redémarre. Le mode automatique se désactive dans le menu clic droit.

Si Claude Code change sa façon de lancer les commandes, BgWatch le détecte, cherche une mise à jour et, s'il n'y en a pas, affiche un bouton **Signaler le problème** qui ouvre une [issue](../../issues) préremplie.

## Limites

- Pas de pourcentage si la commande n'en affiche pas (on voit alors la durée et l'activité).
- Les consoles lancées en administrateur ne sont pas lisibles.
- Git Bash (mintty) : le processus est visible, pas son texte.

## Compiler

Prérequis : .NET 10 SDK, [Inno Setup 6](https://jrsoftware.org/isinfo.php), et [GitHub CLI](https://cli.github.com/) pour publier.

```powershell
dotnet test tests\BgWatch.Tests                # tests automatiques (lancés aussi par release.ps1)
```

```powershell
.\release.ps1 -Version 1.5.0                               # tests + exe + installateur dans dist\ (rien n'est envoyé)
.\release.ps1 -Version 1.5.0 -Publish -Notes "Nouveautés"   # tests, commit, étiquette v1.5.0 et envoi
```

L'envoi de l'étiquette `vX.Y.Z` déclenche [la publication par GitHub](.github/workflows/release.yml) : GitHub teste, compile l'exe et l'installateur, calcule l'empreinte et crée la Release. Les tests tournent aussi à chaque envoi sur `main`.

---

## English

A small Windows taskbar app that shows **what is running in your terminals and in Claude Code**: the command, how long it has been running, and its **progress** (percentage, speed, time left) when the command prints it.

**Install:** download `BgWatch-Setup-x.y.z.exe` from [Releases](../../releases/latest) and run it. If SmartScreen warns you (the installer is not signed), choose **More info → Run anyway**. No admin rights needed, .NET is included. Windows 10/11 64-bit.

**Use:** left-click the icon next to the clock (or press **Ctrl+Alt+B**) to see running tasks; the gear button opens the settings window (theme, notifications, history kept 1/7/30 days…). Right-click a running task → **Notify me when it finishes**. **Today** lists the tasks finished today (with the last line of failures). Commands that show no progress get an estimate from their previous durations ("≈ 60%"). Known commands get an explicit label ("Installing torch", "Cloning repository BgWatch"); git, Docker and Flutter get tool-aware progress, and dev servers show their address.

**Precise titles for Claude (optional):** right-click → **Precise titles for Claude (hook)…** adds an async [hook](https://code.claude.com/docs/en/hooks) to `~/.claude/settings.json` (a backup is kept) so Claude sends BgWatch each command's description and project, and Claude's background bash tasks stay tracked. Uninstalling BgWatch removes the hook.

**Privacy:** BgWatch reads the text shown in your consoles and the output of Claude Code commands to find progress. Nothing you run is sent anywhere. Saved locally in `%USERPROFILE%\.bgwatch`: settings, command durations (short names, no arguments) and the history of finished tasks **including their full command line and last output lines** (7 days by default, can be cleared). Recognised passwords and tokens are replaced with `••••` before anything is displayed or saved; a secret passed with nothing announcing it cannot be detected. The only network requests go to GitHub, to check for and download updates.

**Updates:** once a day BgWatch checks the latest release, verifies the installer's SHA-256 checksum, installs it silently and restarts. If Claude Code changes how it runs commands, BgWatch looks for an update and otherwise offers a **Report the problem** button that opens a prefilled issue.

**Build:** .NET 10 SDK + Inno Setup 6, then `.\release.ps1 -Version x.y.z` (local build in `dist\`). Releases are built and published by GitHub Actions when a `vX.Y.Z` tag is pushed (`.\release.ps1 -Version x.y.z -Publish` creates and pushes the tag).

BgWatch is developed by [**altplus**](https://www.altplus.dev/).
