# BgWatch

*[English below](#english)*

Petite appli de la barre des tâches Windows qui montre **ce qui tourne dans vos terminaux et dans Claude Code** : la commande, depuis combien de temps, et **l'avancement** (pourcentage, vitesse, temps restant) quand la commande l'affiche.

## Installer

1. Téléchargez `BgWatch-Setup-x.y.z.exe` depuis la page [Releases](../../releases/latest).
2. Lancez-le. Windows peut afficher « Windows a protégé votre ordinateur » (l'installateur n'est pas signé) : **Informations complémentaires → Exécuter quand même**.
3. Au premier lancement, un écran d'accueil montre où trouver l'icône et vous laisse choisir vos options.

Pas de droits administrateur, rien d'autre à installer (.NET est inclus). Windows 10 ou 11, 64 bits.

## Utilisation

- **Clic gauche** sur l'icône près de l'horloge : le panneau des tâches en cours.
- **Clic droit** : options (commandes de Claude, notifications, démarrage avec Windows, mises à jour).
- **Clic droit sur une tâche** : copier la ligne de commande ou arrêter le processus.
- Une notification signale la fin de chaque tâche de plus de 10 secondes.

## Ce que BgWatch lit

Pour trouver les pourcentages, BgWatch lit le texte affiché dans vos consoles (PowerShell, cmd, bash) et la sortie des commandes lancées par Claude Code (`%TEMP%\claude\…\*.output`). Tout reste sur votre PC : rien n'est enregistré ni envoyé. La seule connexion réseau sert à vérifier la dernière version sur GitHub.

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
.\release.ps1 -Version 1.0.1            # compile l'exe et l'installateur dans dist\
.\release.ps1 -Version 1.0.1 -Publish   # + commit, tag, push et Release GitHub
```

---

## English

A small Windows taskbar app that shows **what is running in your terminals and in Claude Code**: the command, how long it has been running, and its **progress** (percentage, speed, time left) when the command prints it.

**Install:** download `BgWatch-Setup-x.y.z.exe` from [Releases](../../releases/latest) and run it. If SmartScreen warns you (the installer is not signed), choose **More info → Run anyway**. No admin rights needed, .NET is included. Windows 10/11 64-bit.

**Use:** left-click the icon next to the clock to see running tasks; right-click for options. A notification tells you when a task longer than 10 seconds finishes.

**Privacy:** BgWatch reads the text shown in your consoles and the output of Claude Code commands to find progress. Nothing is saved or sent anywhere; the only network request checks GitHub for the latest version.

**Updates:** once a day BgWatch checks the latest release, verifies the installer's SHA-256 checksum, installs it silently and restarts. If Claude Code changes how it runs commands, BgWatch looks for an update and otherwise offers a **Report the problem** button that opens a prefilled issue.

**Build:** .NET 10 SDK + Inno Setup 6, then `.\release.ps1 -Version x.y.z [-Publish]`.
