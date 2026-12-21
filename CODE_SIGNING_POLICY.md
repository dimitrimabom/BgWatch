# Code signing policy / Politique de signature

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## What is signed / Ce qui est signé

The Windows installers published on the [Releases](https://github.com/dimitrimabom/BgWatch/releases) page:
`BgWatch-Setup-<version>.exe` (64-bit) and `BgWatch-x86-Setup-<version>.exe` (32-bit).

They are built only by the GitHub Actions workflow [`release.yml`](.github/workflows/release.yml) from the tagged source
of this repository, then sent to SignPath for signing. Nothing built on a personal machine is ever signed.

Les installateurs Windows de la page Releases sont compilés uniquement par le workflow GitHub Actions `release.yml`, à partir
de la source étiquetée de ce dépôt, puis envoyés à SignPath pour être signés. Rien de ce qui est compilé sur une machine
personnelle n'est signé.

## Team roles / Rôles

- Committers and reviewers: [dimitrimabom](https://github.com/dimitrimabom)
- Approvers: [dimitrimabom](https://github.com/dimitrimabom)

Every signing request is approved manually by an approver. All team members use multi-factor authentication on GitHub
and SignPath.

## Privacy / Vie privée

BgWatch sends no data to its authors or to any third party. Its only network traffic:

- **Update check** — it reads the latest release from GitHub (`api.github.com`), and downloads an installer only when the
  user clicks the update button.
- **Phone link** — only when the user turns it on in the settings: it listens on the local network for the paired BgWatch
  Android app, announces itself there by UDP broadcast, and sends it notifications encrypted with AES-256-GCM.
  Nothing leaves the local network.

Everything else (task list, history, quota readings) stays in `%USERPROFILE%\.bgwatch` on the user's PC.

BgWatch n'envoie aucune donnée à ses auteurs ni à un tiers. Seul trafic réseau : la vérification des mises à jour sur
GitHub, et, si l'utilisateur l'active, le lien chiffré avec l'appli Android sur le réseau local. Tout le reste reste dans
`%USERPROFILE%\.bgwatch`.
