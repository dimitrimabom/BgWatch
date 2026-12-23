# BgWatch

**English** · [Français](#français) · [Website](https://bgwatch.vercel.app/) · [Download](../../releases/latest)

**See what is running in your terminals and in Claude Code, and how far it is, from the Windows taskbar.**

You start a download, a build or an install, then move on to something else. BgWatch keeps an eye on it: what it is doing, for how long, and its progress.

<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/img/en/panel-dark.png">
    <img src="docs/img/en/panel-light.png" alt="BgWatch panel: a git clone, an install, a build and a dev server" width="420">
  </picture>
</p>

## Features

- **Clear titles** — “Installing torch”, “Cloning repository linux”, “Building the Android APK of my-app (release)”, with the exact command right below. An unknown command simply keeps its name.
- **Progress** — percentage, speed and time left when the command prints them. Dedicated rules for **git** (one overall percentage that never goes back), **Docker** (all layers together) and **Flutter** (current step, then the file produced).
- **Estimates** — a command that shows no progress gets one from its previous runs, marked “≈”.
- **Dev servers** — `npm run dev`, `python -m http.server`… show their address instead of an endless bar.
- **Claude Code** — the commands Claude runs show up too, with their project.
- **Projects** — tasks are grouped under a heading showing the project's state (running, stuck, failed), even when only one project runs.
- **Stuck tasks** — a command with no CPU, disk or new output for a while (10 minutes by default) is flagged “maybe stuck”, never a dev server.
- **AI agents** — Claude Code, Codex, Gemini… can announce their long tasks, progress and waits for your answer through BgWatch's MCP server (**Settings → Agents**).
- **Resources** — hover a task to see what it has used since it started: CPU now and on average, memory now and at its peak, and the volume read and written. A cleaner panel too: one thin line per AI quota, three lines per task. The technical detail under each task can be turned on in Settings.
- **Shortcuts** — right-click a task → **Open folder**, **Open a terminal here**, or, on a failure, **Copy failure report** (ready to paste into Claude, secrets masked). On a finished task, **Run again…** shows the exact command, then runs it in its original folder and shell (cmd, PowerShell or Git Bash), in a new window.
- **Chain** — right-click a running task → **Run a command when it finishes…**: type the next command (for example `npm test` after a build). BgWatch starts it in the same folder, with the same shell, once the task ends — only if it succeeds, or always. Never after a stop you asked for (Ctrl+C, closed window). A link icon marks chained tasks; closing BgWatch forgets the chain.
- **History** — finished tasks are kept across restarts (7 days by default), with the last line of failures. It is sorted by day and by project, repeated commands are merged into one “×N” line. A search box finds a task by its name, command, project or shell, and the **Claude**, **Terminal** and **Failures** buttons filter it.
- **Which agent to use next** — when one agent is near its limit (80 % or more, on a measured figure) and another has room (under 50 %), the panel says so under the quotas. Each agent is judged on its own gauges, never compared percent to percent; turn it off in Settings → Quotas.
- **Notifications** — for tasks longer than 30 seconds, or right-click a task → **Notify me when it finishes**. Rules per command or per project (always, never, only past 5 or 15 min) from the same menu → **Notifications**, a daily summary at the hour you pick, and, if you want, a copy on your phone with the BgWatch app for Android on the same Wi-Fi (off by default, sent only when you are away from the PC). BgWatch only alerts you about a failure, an agent waiting for your answer, or a long task that finished; stuck tasks stay in the panel.

## Install

1. Download `BgWatch-Setup-x.y.z.exe` from the [latest release](../../releases/latest). For 32-bit Windows 10, take `BgWatch-x86-Setup-x.y.z.exe`.
2. Run it. The installer is not signed, so Windows may show “Windows protected your PC”: choose **More info → Run anyway**.
3. On first launch, a welcome screen shows where the icon lives and lets you pick your options.

Windows 10 or 11. BgWatch installs without admin rights. It uses the .NET 10 Desktop Runtime: if it is missing, the installer downloads it from Microsoft (about 60 MB) and Windows asks for permission once.

Silent install: `BgWatch-Setup-x.y.z.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`

### Android app (optional)

To get notifications on your phone without going through the Internet: in **Settings → Notifications**, turn on **BgWatch app for Android**. A window shows a QR code to download `BgWatch-Android.apk` with the phone's camera (Android 8 or later; allow the install if Android asks), then a second one to scan in the app. Besides the alerts, the app shows **what is running right now** on the PC (tasks with their project and elapsed time, agents waiting for your answer, quotas), updated live; turn it off with **Show what is running on the phone**. **The app updates itself from the PC:** BgWatch keeps the latest `BgWatch-Android.apk` (downloaded with the releases, SHA-256 checked) and, when the phone connects with an older version, the app shows an **Update** screen. The file travels over the same encrypted link, the phone checks its checksum, then Android asks you to confirm the install (the first time, allow BgWatch to install apps in Android's settings). The phone never contacts the Internet. The phone must be on the same Wi-Fi as the PC. The first time, Windows asks whether BgWatch may use the network: allow **private networks**.

## Use

| Do this | To get |
|---|---|
| Click the icon next to the clock, or press **Ctrl+Alt+B** | The panel with running tasks |
| **Pin** button in the panel | The panel stays open, above other windows |
| **Gear** button, or right-click the icon → **Settings…** | One scrolling page: tracking, quota (per agent), notifications, panel and system |
| Right-click a task | Copy its command line or last lines, get notified, set a notification rule for its command or project, stop the process |

### Precise titles for Claude (optional)

**Settings → Tasks → Precise titles for Claude Code** adds a [hook](https://code.claude.com/docs/en/hooks) to your Claude Code settings (`~/.claude/settings.json`, a backup is kept). BgWatch then receives each command's description and project, keeps following Claude's background bash tasks, and tells you when a Claude session is waiting for your permission or answer. The hook runs in the background, writes nothing while BgWatch is closed, and is removed when you uninstall BgWatch.

### Let your agents report their work (MCP)

BgWatch includes a small [MCP](https://modelcontextprotocol.io) server (`BgWatch.exe --mcp`). Plug it into Claude Code, Codex, Gemini, Cursor… and the agent can announce a long task (`task_start`), its progress (`task_update`), its end (`task_end`) or that it is waiting for you (`needs_input`). It then shows in the panel like any other task, grouped by project. **Settings → Agents → Copy the install prompt**: paste it into a new conversation with your agent and it installs everything itself (the MCP server and the sentence that makes it think of using it). Claude can also pass your real plan usage (`report_quota`, from the limits tool of the desktop app): the Claude gauges then show exact numbers instead of estimates. It only forwards what its own tool reports, on this PC. The ↻ button on the Claude card asks for a fresh reading: it copies a prompt to paste into a Claude conversation (one tiny request) and reminds Claude to answer at its next task announced to BgWatch; the line under the name shows how old the reading is.

## Privacy

- **What BgWatch reads:** running programs, their command line and folder, the text shown in your consoles, and the output of Claude Code commands.
- **Cursor and GitHub Copilot quota:** neither writes its quota on your PC, so BgWatch reads nothing and contacts nothing: you type the monthly % shown on your account's usage page, kept in `%USERPROFILE%\.bgwatch\quota-snapshots.json`.
- **Codex quota:** BgWatch reads the limits Codex itself writes in its sessions (`%USERPROFILE%\.codex\sessions`): percent used, window length and reset time, nothing else, never the text. Exact figures, nothing to enter, no connection.
- **Claude quota:** to estimate your 5-hour and weekly quota, BgWatch reads Claude Code's logs (`%USERPROFILE%\.claude\projects`) and keeps only the time, model, folder and token counts of each reply, never the text of your conversations. It does not read your Claude credentials and does not contact claude.ai. The real figures you type in (or that a Claude session drops in `quota-snapshot.json`) are kept in `%USERPROFILE%\.bgwatch\quota-snapshots.json`. If you accept the Claude Code hook, BgWatch also sets itself as Claude Code's status line (only if you have none) to get the exact figure when you use Claude in a terminal; it is removed when you uninstall BgWatch. You can hide the card in **Settings → Quota**.
- **Antigravity (Gemini) quota:** BgWatch reads Antigravity's local transcripts (`%USERPROFILE%\.gemini\antigravity\brain\…\transcript_full.jsonl`) and keeps only the time and token counts of each model step, never the text. It does not read your Google credentials and does not contact Google. Google does not publish quota sizes, so BgWatch shows a percentage only once you type in a reading from Antigravity (model picker → View Usage); it is kept with the others in `quota-snapshots.json`.
- **What it saves, on your PC only** (`%USERPROFILE%\.bgwatch`): your settings, command durations, the history of finished tasks with their command line and last lines, and the cost of each day's Claude and Antigravity usage (one total per day, kept 13 months, so Settings → Quotas can show past usage beyond the 8 days read from the logs).
- **Passwords and tokens** in recognised forms (`--password x`, `TOKEN=x`, `Authorization: …`, `https://user:secret@…`, GitHub, OpenAI or AWS tokens…) are replaced with `••••` before anything is displayed or saved. A secret passed with nothing announcing it cannot be detected. Right-click the history header to clear it.
- **What goes over the Internet:** only the update check and installer download from GitHub, plus the .NET download from Microsoft if it is missing at install time. Nothing you run is sent, and there is no account and no usage tracking.
- **Android app (off by default):** when you turn it on, BgWatch listens on your local network (TCP port 47821) and announces itself there every 5 seconds (UDP port 47822, only the PC's random identifier and port). Only a phone that scanned the pairing QR code can connect: that code holds a key made on your PC, and every message is encrypted with it (AES-256-GCM). The phone receives the title, result and duration of the alerts, and, unless you turn the live view off, the title, project, elapsed time and progress of running tasks, who is waiting for an answer, and the quota percentages: the same things the panel shows, never the command line or any conversation. It all comes directly from the PC: nothing goes through the Internet or any server. **Unpair all phones** makes a new key. The app has no account, no tracking and no Internet access beyond your Wi-Fi; its QR scanner comes from Google Play services and needs no camera permission.
- **Missed-command log (on unless you turn it off):** if Claude Code's hook announces a command that is running but BgWatch doesn't show it, one short line is added to `%USERPROFILE%\.bgwatch\claude-missed.log` (200 KB at most): the time, the program's name (e.g. `npm`), the project folder's name, and the state of Claude's shells. Never the command, its arguments or its description. Nothing is sent; you can read it, attach it to a report, or turn it off in **Settings → Tasks**.
- **AI agents (MCP, on unless you turn it off):** the MCP server only writes the short messages an agent sends it (task title, progress, result; secrets masked, texts shortened) to `%USERPROFILE%\.bgwatch\agents`, which BgWatch reads and deletes. It opens no network connection and reads nothing on your PC.

## Updates

Every 4 hours, BgWatch checks the latest [release](../../releases). When a new version is out, a window shows what's new (the release notes) with **Update now** or **Later**; the installer's SHA-256 checksum is verified before it installs and restarts. Tick **Install future updates without asking** (or **Settings → System**) to skip the window. A **⬇** button also appears at the top of the panel while a version is waiting, and the **Updates** box (bottom left of the settings) shows the download. You can check by hand from there, or right-click the icon → **Check for updates**.

If Claude Code changes how it runs commands, BgWatch notices, looks for an update and otherwise offers to [report the problem](../../issues).

## Limits

- No percentage when a command prints none and has never run before (you still see its duration and activity).
- Consoles run as administrator cannot be read.
- Git Bash (mintty): the process is visible, not its text.

## Build

You need the .NET 10 SDK and [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
dotnet test tests\BgWatch.Tests
```

```powershell
.\release.ps1 -Version x.y.z
```

This builds both installers into `dist\` and sends nothing. To publish, add `-Publish -Notes "What's new"`: it tags `vx.y.z` and pushes it, and [GitHub Actions](.github/workflows/release.yml) tests, builds and creates the release, with the signed Android app.

The Android app (Kotlin) is in `android\`: `cd android; .\gradlew assembleDebug` with the Android SDK and JDK 17 or later.

---

## Français

[English](#bgwatch) · [Site web](https://bgwatch.vercel.app/) · [Télécharger](../../releases/latest)

**Voyez ce qui tourne dans vos terminaux et dans Claude Code, et où ça en est, depuis la barre des tâches de Windows.**

Vous lancez un téléchargement, une compilation ou une installation, puis vous passez à autre chose. BgWatch garde un œil dessus : ce que ça fait, depuis combien de temps, et l'avancement.

<p>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/img/panel-dark.png">
    <img src="docs/img/panel-light.png" alt="Panneau BgWatch : un clonage git, une installation, une compilation et un serveur de développement" width="420">
  </picture>
</p>

### Fonctions

- **Des titres clairs** : « Installation de torch », « Téléchargement du dépôt linux », « Compilation de l'APK Android de mon-appli (release) », avec la commande exacte juste en dessous. Une commande inconnue garde simplement son nom.
- **L'avancement** : pourcentage, vitesse et temps restant quand la commande les affiche. Des règles propres à **git** (un pourcentage global qui ne recule pas), **Docker** (toutes les couches ensemble) et **Flutter** (l'étape en cours, puis le fichier produit).
- **Des estimations** : une commande qui n'affiche rien en reçoit une d'après ses exécutions précédentes, marquée « ≈ ».
- **Les serveurs de développement** : `npm run dev`, `python -m http.server`… affichent leur adresse au lieu d'une barre sans fin.
- **Claude Code** : les commandes lancées par Claude apparaissent aussi, avec leur projet.
- **Des projets** : les tâches sont rangées sous un intitulé de projet (même quand il n'y en a qu'un seul) qui montre l'état du projet (en cours, bloquées, échecs).
- **Les tâches bloquées** : une commande sans CPU, sans disque ni nouvelle ligne depuis un moment (10 minutes par défaut) est signalée « peut-être bloquée », jamais un serveur de développement.
- **Des agents IA** : Claude Code, Codex, Gemini… peuvent annoncer leurs tâches longues, leur avancement et leurs attentes de réponse par le serveur MCP de BgWatch (**Réglages → Agents**).
- **Des ressources** : en survolant une tâche, on voit ce qu'elle a consommé depuis son départ : CPU actuel et moyen, mémoire actuelle et à son pic, volume lu et écrit. Un panneau plus épuré : une ligne fine par quota d'IA, trois lignes par tâche. Le détail technique sous chaque tâche s'active dans les réglages.
- **Des raccourcis** : clic droit sur une tâche → **Ouvrir le dossier**, **Ouvrir un terminal ici** ou, sur un échec, **Copier le rapport d'échec** (prêt à coller dans Claude, secrets masqués). Sur une tâche terminée, **Relancer…** montre la commande exacte, puis l'exécute dans son dossier et son shell d'origine (cmd, PowerShell ou Git Bash), dans une nouvelle fenêtre.
- **Enchaîner** : clic droit sur une tâche en cours → **Enchaîner une commande à la fin…** : tapez la commande suivante (par exemple `npm test` après un build). BgWatch la lance dans le même dossier, avec le même shell, quand la tâche se termine : seulement si elle réussit, ou dans tous les cas. Jamais après un arrêt voulu (Ctrl+C, fenêtre fermée). Un maillon repère les tâches enchaînées ; fermer BgWatch oublie l'enchaînement.
- **Un historique** : les tâches terminées sont conservées d'un démarrage à l'autre (7 jours par défaut), avec la dernière ligne des échecs. Il est rangé par jour et par projet, les commandes répétées sont fusionnées en une ligne « ×N ». Un champ de recherche retrouve une tâche par son nom, sa commande, son projet ou son shell, et les boutons **Claude**, **Terminal** et **Échecs** le filtrent.
- **Vers quel agent basculer** : quand un agent approche de sa limite (80 % ou plus, sur un chiffre relevé) et qu'un autre a de la marge (moins de 50 %), le panneau le dit sous les quotas. Chaque agent est jugé sur ses propres jauges, jamais comparées d'un pourcentage à l'autre ; désactivable dans Réglages → Quotas.
- **Des notifications** : pour les tâches de plus de 30 secondes, ou clic droit sur une tâche → **Me prévenir quand elle se termine**. Des règles par commande ou par projet (toujours, jamais, seulement au-delà de 5 ou 15 min) depuis le même menu → **Notifications**, un bilan de la journée à l'heure choisie et, si vous le voulez, une copie sur le téléphone avec l'appli BgWatch pour Android sur le même Wi-Fi (désactivée par défaut, envoyée seulement quand vous n'êtes pas au PC). BgWatch ne vous prévient que d'un échec, d'un agent qui attend votre réponse ou d'une tâche longue qui se termine ; les tâches bloquées restent dans le panneau.

### Installer

1. Téléchargez `BgWatch-Setup-x.y.z.exe` depuis la [dernière version](../../releases/latest). Pour Windows 10 32 bits, prenez `BgWatch-x86-Setup-x.y.z.exe`.
2. Lancez-le. L'installateur n'est pas signé, Windows peut donc afficher « Windows a protégé votre ordinateur » : **Informations complémentaires → Exécuter quand même**.
3. Au premier lancement, un écran d'accueil montre où se trouve l'icône et vous laisse choisir vos options.

Windows 10 ou 11. BgWatch s'installe sans droits administrateur. Il utilise le .NET 10 Desktop Runtime : s'il manque, l'installateur le télécharge chez Microsoft (environ 60 Mo) et Windows demande une autorisation, une seule fois.

Installation silencieuse : `BgWatch-Setup-x.y.z.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`

#### Appli Android (optionnelle)

Pour recevoir les notifications sur le téléphone sans passer par Internet : dans **Réglages → Notifications**, activez **Appli BgWatch pour Android**. Une fenêtre affiche un QR code à scanner avec l'appareil photo pour télécharger `BgWatch-Android.apk` (Android 8 ou plus récent ; autorisez l'installation si Android le demande), puis un second à scanner dans l'appli. Outre les alertes, l'appli montre **ce qui tourne en ce moment** sur le PC (tâches avec leur projet et leur durée, agents qui attendent votre réponse, quotas), mis à jour en direct ; coupez-le avec **Montrer ce qui tourne sur le téléphone**. **L'appli se met à jour depuis le PC :** BgWatch garde la dernière `BgWatch-Android.apk` (téléchargée avec les versions, empreinte SHA-256 vérifiée) et, quand le téléphone se connecte avec une version plus ancienne, l'appli affiche un écran **Mise à jour**. Le fichier passe par le même lien chiffré, le téléphone vérifie son empreinte, puis Android demande de confirmer l'installation (la première fois, autorisez BgWatch à installer des applis dans les réglages d'Android). Le téléphone ne contacte jamais Internet. Le téléphone doit être sur le même Wi-Fi que le PC. La première fois, Windows demande si BgWatch peut utiliser le réseau : autorisez les **réseaux privés**.

### Utilisation

| Faites ceci | Pour obtenir |
|---|---|
| Clic sur l'icône près de l'horloge, ou **Ctrl+Alt+B** | Le panneau des tâches en cours |
| Bouton **épingle** du panneau | Le panneau reste ouvert, au-dessus des autres fenêtres |
| **Roue dentée**, ou clic droit sur l'icône → **Réglages…** | Une seule page qui défile : suivi, quota (par agent), notifications, panneau et système |
| Clic droit sur une tâche | Copier sa commande ou ses dernières lignes, être prévenu, régler les notifications de sa commande ou de son projet, arrêter le processus |

#### Titres précis pour Claude (optionnel)

**Réglages → Tâches → Titres précis pour Claude Code** ajoute un [hook](https://code.claude.com/docs/en/hooks) à vos réglages Claude Code (`~/.claude/settings.json`, avec une copie de sauvegarde). BgWatch reçoit alors la description et le projet de chaque commande, continue de suivre les tâches de fond bash de Claude, et vous prévient quand une session Claude attend votre autorisation ou votre réponse. Le hook tourne en arrière-plan, n'écrit rien quand BgWatch est fermé, et il est retiré à la désinstallation.

### Vos agents annoncent leur travail (MCP)

BgWatch contient un petit serveur [MCP](https://modelcontextprotocol.io) (`BgWatch.exe --mcp`). Branché sur Claude Code, Codex, Gemini, Cursor…, l'agent peut annoncer une tâche longue (`task_start`), son avancement (`task_update`), sa fin (`task_end`) ou qu'il attend votre réponse (`needs_input`). Elle apparaît alors dans le panneau comme les autres, rangée par projet. **Réglages → Agents → Copier le prompt d'installation** : collez-le dans une nouvelle conversation de votre agent, il installe tout lui-même (le serveur MCP et la phrase qui lui fait penser à s'en servir). Claude peut aussi transmettre l'usage réel de votre abonnement (`report_quota`, d'après l'outil de limites de l'appli de bureau) : les jauges Claude affichent alors des chiffres exacts au lieu d'estimations. Il ne fait que relayer ce que son propre outil indique, sur ce PC. Le bouton ↻ de la carte Claude demande un relevé frais : il copie un prompt à coller dans une conversation Claude (une toute petite requête) et le rappelle à Claude à sa prochaine tâche annoncée à BgWatch ; la ligne sous le nom indique l'âge du relevé.

### Confidentialité

- **Ce que BgWatch lit :** les programmes en cours, leur ligne de commande et leur dossier, le texte affiché dans vos consoles et la sortie des commandes de Claude Code.
- **Quota Cursor et GitHub Copilot :** aucun des deux n'écrit son quota sur votre PC, donc BgWatch ne lit rien et ne contacte rien : vous saisissez le % mensuel affiché sur la page d'usage de votre compte, gardé dans `%USERPROFILE%\.bgwatch\quota-snapshots.json`.
- **Quota Codex :** BgWatch lit les limites que Codex note lui-même dans ses sessions (`%USERPROFILE%\.codex\sessions`) : pourcentage utilisé, durée de la fenêtre et heure de remise à zéro, rien d'autre, jamais le texte. Chiffres exacts, rien à saisir, aucune connexion.
- **Quota Claude :** pour estimer votre quota de 5 heures et de la semaine, BgWatch lit les journaux de Claude Code (`%USERPROFILE%\.claude\projects`) et n'en garde que l'heure, le modèle, le dossier et le nombre de tokens de chaque réponse, jamais le texte de vos conversations. Il ne lit pas vos identifiants Claude et ne contacte pas claude.ai. Les vrais chiffres que vous saisissez (ou qu'une session Claude dépose dans `quota-snapshot.json`) sont gardés dans `%USERPROFILE%\.bgwatch\quota-snapshots.json`. Si vous acceptez le hook de Claude Code, BgWatch se branche aussi sur sa barre d'état (seulement si vous n'en avez pas) pour avoir le chiffre exact quand vous utilisez Claude en terminal ; elle est retirée à la désinstallation. La carte se masque dans **Réglages → Quota**.
- **Quota Antigravity (Gemini) :** BgWatch lit les transcriptions locales d'Antigravity (`%USERPROFILE%\.gemini\antigravity\brain\…\transcript_full.jsonl`) et n'en garde que l'heure et le nombre de tokens de chaque étape du modèle, jamais le texte. Il ne lit pas vos identifiants Google et ne contacte pas Google. Google ne publie pas la taille des quotas : BgWatch n'affiche un pourcentage qu'une fois un relevé saisi depuis Antigravity (sélecteur de modèle → View Usage) ; il est gardé avec les autres dans `quota-snapshots.json`.
- **Ce qu'il enregistre, sur votre PC uniquement** (`%USERPROFILE%\.bgwatch`) : vos réglages, la durée des commandes, l'historique des tâches terminées avec leur ligne de commande et leurs dernières lignes, et le coût de chaque jour d'usage de Claude et d'Antigravity (un total par jour, gardé 13 mois, pour que Réglages → Quotas montre la consommation passée au-delà des 8 jours relus dans les journaux).
- **Les mots de passe et jetons** de forme reconnue (`--password x`, `TOKEN=x`, `Authorization: …`, `https://nom:secret@…`, jetons GitHub, OpenAI ou AWS…) sont remplacés par `••••` avant d'être affichés ou enregistrés. Un secret passé sans rien qui l'annonce ne peut pas être reconnu. Clic droit sur l'en-tête de l'historique pour l'effacer.
- **Ce qui passe par Internet :** seulement la recherche de mises à jour et le téléchargement de l'installateur, sur GitHub, plus celui de .NET chez Microsoft s'il manque à l'installation. Rien de ce que vous exécutez n'est envoyé, et il n'y a ni compte ni statistiques d'usage.
- **Appli Android (désactivée par défaut) :** une fois activée, BgWatch écoute sur votre réseau local (port TCP 47821) et s'y annonce toutes les 5 secondes (port UDP 47822, seulement l'identifiant tiré au hasard du PC et son port). Seul un téléphone qui a scanné le QR code d'association peut se connecter : ce code contient une clé créée sur votre PC, et chaque message est chiffré avec elle (AES-256-GCM). Le téléphone reçoit le titre, le résultat et la durée des alertes et, sauf si vous coupez la vue en direct, le titre, le projet, la durée et l'avancement des tâches en cours, qui attend une réponse et les pourcentages de quota : ce que le panneau affiche déjà, jamais la ligne de commande ni une conversation. Tout vient directement du PC : rien ne passe par Internet ni par un serveur. **Dissocier tous les téléphones** crée une nouvelle clé. L'appli n'a ni compte ni suivi et ne sort pas de votre Wi-Fi ; son lecteur de QR code vient des services Google Play et ne demande pas l'accès à l'appareil photo.
- **Journal des commandes manquées (activé sauf si vous le coupez) :** si le hook de Claude Code annonce une commande qui tourne mais que BgWatch ne l'affiche pas, une courte ligne est ajoutée à `%USERPROFILE%\.bgwatch\claude-missed.log` (200 Ko au plus) : l'heure, le nom du programme (ex. `npm`), le nom du dossier du projet et l'état des shells de Claude. Jamais la commande, ses arguments ni sa description. Rien n'est envoyé ; vous pouvez le lire, le joindre à un signalement, ou le couper dans **Réglages → Tâches**.
- **Agents IA (MCP, activé sauf si vous le coupez) :** le serveur MCP écrit seulement les courts messages qu'un agent lui envoie (titre de la tâche, avancement, résultat ; secrets masqués, textes raccourcis) dans `%USERPROFILE%\.bgwatch\agents`, que BgWatch lit puis supprime. Il n'ouvre aucune connexion réseau et ne lit rien sur votre PC.

### Mises à jour

Toutes les 4 heures, BgWatch vérifie la dernière [version publiée](../../releases). Quand une nouvelle version sort, une fenêtre montre les nouveautés (les notes de la version) avec **Mettre à jour maintenant** ou **Plus tard** ; l'empreinte SHA-256 de l'installateur est contrôlée avant l'installation et le redémarrage. Cochez **Installer les prochaines mises à jour sans me demander** (ou **Réglages → Système**) pour ne plus voir la fenêtre. Un bouton **⬇** reste aussi en haut du panneau tant qu'une version attend, et le bloc **Mises à jour** (en bas à gauche des réglages) montre le téléchargement. On peut lancer une recherche à la main, ou clic droit sur l'icône → **Rechercher les mises à jour**.

Si Claude Code change sa façon de lancer les commandes, BgWatch le détecte, cherche une mise à jour et, sinon, propose de [signaler le problème](../../issues).

### Limites

- Pas de pourcentage si la commande n'en affiche pas et n'a jamais tourné (la durée et l'activité restent visibles).
- Les consoles lancées en administrateur ne sont pas lisibles.
- Git Bash (mintty) : le processus est visible, pas son texte.

### Compiler

Il faut le SDK .NET 10 et [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
dotnet test tests\BgWatch.Tests
```

```powershell
.\release.ps1 -Version x.y.z
```

Cela fabrique les deux installateurs dans `dist\` sans rien envoyer. Pour publier, ajoutez `-Publish -Notes "Nouveautés"` : l'étiquette `vx.y.z` est créée et envoyée, puis [GitHub Actions](.github/workflows/release.yml) teste, compile et crée la version, avec l'appli Android signée.

L'appli Android (Kotlin) est dans `android\` : `cd android; .\gradlew assembleDebug` avec le SDK Android et un JDK 17 ou plus récent.

---

<p>
  <!-- Mode sombre de GitHub : logo au « plus » blanc. Partout ailleurs : le badge sur fond blanc. -->
  <a href="https://www.altplus.dev/">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="assets/altplus-logo-dark.png">
      <img src="assets/altplus-logo-badge.png" alt="altplus" height="40">
    </picture>
  </a>
  <br><sub>Developed by · Développé par <a href="https://www.altplus.dev/"><b>altplus</b></a> — <a href="LICENSE">MIT</a></sub>
</p>

## Signature du code / Code signing

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org). Voir / see [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).
