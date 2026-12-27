# LenovoPowerSwitch

Change le mode de performance d'un PC portable Lenovo Legion depuis la zone de notification de Windows, sans ouvrir Lenovo Vantage.

| Icône | Mode | Dans Lenovo Vantage |
|---|---|---|
| **L** sur fond vert | ECO | Mode silencieux |
| **L** sur fond orange | Équilibré | Mode équilibré |
| **L** sur fond rouge | Performance | Mode de performance |

L'icône est grise si le mode est personnalisé ou illisible.

- **Clic droit** sur l'icône : les trois modes sont directement dans le menu.
- **Clic gauche** : la fenêtre, avec les trois modes et les températures du processeur et de la carte graphique.
- L'icône suit aussi les changements faits avec Fn+Q ou Lenovo Vantage, en 2 secondes environ.
- Comme dans Lenovo Vantage, le mode Performance n'est proposé que sur secteur.

## Installer ou mettre à jour

Dans PowerShell :

```powershell
irm https://github.com/BinaryRulez/LenovoPowerSwitch/releases/latest/download/install.ps1 | iex
```

Ou télécharger `LenovoPowerSwitch.exe` depuis la [dernière version](https://github.com/BinaryRulez/LenovoPowerSwitch/releases/latest) et le lancer. Windows demande les droits administrateur une seule fois. L'utilitaire démarre ensuite avec Windows.

Ensuite : clic droit sur l'icône, « Rechercher une mise à jour ». Un clic sur la notification l'installe, ou plus tard « Installer la mise à jour x.y.z » dans le même menu.

Pour le retirer : Paramètres > Applications > Applications installées.

## Compatibilité

Windows 10 ou 11, sur les PC de jeu Lenovo qui ont l'interface WMI `LENOVO_GAMEZONE_DATA` (Legion, LOQ, IdeaPad Gaming). Développé pour un Legion Pro 5 16ARX8.

## Fonctionnement

Le mode est lu et changé par `GetSmartFanMode` et `SetSmartFanMode`, l'interface [décrite dans la documentation du noyau Linux](https://docs.kernel.org/wmi/devices/lenovo-wmi-gamezone.html). Windows la réserve aux administrateurs : l'exe est donc installé dans `Program Files` et lancé par une tâche planifiée. Il n'accède à Internet que pour « Rechercher une mise à jour » et l'installer, depuis GitHub.

## Compiler

```
dotnet build src -c Release
```

Une nouvelle version est publiée automatiquement quand `<Version>` change dans `src/LenovoPowerSwitch.csproj` sur `main`.

Projet indépendant, sans lien avec Lenovo. Licence MIT.
