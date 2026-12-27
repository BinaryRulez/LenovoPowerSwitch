# LenovoPowerSwitch

Change le mode de performance d'un PC portable Lenovo Legion depuis la zone de notification de Windows, sans ouvrir Lenovo Vantage.

| Icône | Mode | Dans Lenovo Vantage |
|---|---|---|
| **L** sur fond vert | ECO | Mode silencieux |
| **L** sur fond orange | Équilibré | Mode équilibré |
| **L** sur fond rouge | Performance | Mode de performance |
| **L** sur fond violet | Perso | Mode personnalisé |

L'icône est grise si le mode est illisible, ou personnalisé par un autre logiciel.

- **Clic droit** sur l'icône : les modes sont directement dans le menu.
- **Clic gauche** : la fenêtre, avec les trois modes et les températures du processeur et de la carte graphique.
- L'icône suit aussi les changements faits avec Fn+Q ou Lenovo Vantage, en 2 secondes environ.
- Comme dans Lenovo Vantage, le mode Performance n'est proposé que sur secteur.

## Sur mesure

À droite de la fenêtre, ou dans le menu du clic droit : une vitesse de ventilateur et une température maximale du processeur, tenues toutes les deux. Cela marche dans les trois modes, et chaque mode garde ses propres réglages. Le programme baisse ou relève la fréquence maximale du processeur, par pas de 0,1 GHz, pour garder la meilleure vitesse possible. La fenêtre indique la limite en place et ce qui l'impose.

- **Ventilateur** : il tourne au moins à la vitesse choisie. S'il accélère, le processeur est ralenti jusqu'à ce qu'il revienne. Si c'est la carte graphique qui chauffe, cela peut ne pas suffire : la fenêtre le dit.
- **Puissance** : celle du mode en cours. Le PC ne laisse régler son ventilateur que dans son mode « personnalisé » : le programme y passe et lui donne les limites de puissance du mode choisi.
- **Arrêter** : bouton « Désactiver », ou n'importe lequel des trois modes, ou Fn+Q. Sur batterie, le réglage est en pause.

## Perso

Un quatrième mode, avec tes propres puissances. « Copier » reprend celles d'ECO, d'Équilibré ou de Performance, puis chaque curseur se règle dans la plage que le PC autorise :

- **Carte graphique** : puissance, température maximale, Dynamic Boost, marge sur secteur, puissance cédée au processeur.
- **Processeur** : puissance en jeu (quand la carte graphique travaille), seul, en pointe et en pic.

Le programme tient aussi la vitesse du ventilateur en jeu. S'il accélère trop, la carte graphique perd jusqu'à la moitié de sa marge, par pas de 5 W. Ensuite le processeur ralentit, et la carte graphique ne descend au minimum qu'en dernier. La puissance remonte quand le ventilateur le permet, sans dépasser ton réglage.

Le bouton « Copier » d'un mode prend sa couleur quand toutes les puissances sont celles de ce mode. Perso peut quand même être plus lent que le mode d'origine : il tient aussi le ventilateur et la température du processeur.

« OK » à côté d'une valeur : le PC l'a gardée. « ≠ » : il en garde une autre. Lenovo Vantage peut les changer : ferme-le dans ce cas.

## ECO Test

Un mode temporaire, pour savoir si le PC garde la ventilation d'ECO quand on change d'autres réglages. Pendant un jeu, sur une scène fixe, le programme mesure ce que le PC fait vraiment : watts, fréquences, FPS, températures, ventilateur.

1. Dans le jeu, désactive V-Sync et la limite de FPS.
2. Choisis « ECO Test », lance un test, puis reviens tout de suite dans le jeu.
3. À la notification, clique sur « Copier le résultat ».

Le test 1 (puissance) demande une scène lourde, sous 55 FPS. Le test 2 (limiteur à 60 FPS) demande une scène légère, et arrête les services Lenovo Vantage et Legion Zone pendant une minute environ. Le ventilateur ne reçoit que sa table d'usine. À la fin, le PC revient en ECO avec ses valeurs d'usine. Après un plantage, elles sont remises au démarrage suivant.

## Sécurités

- Le programme ne peut pas ralentir le ventilateur sous la courbe d'usine : la table envoyée est toujours au moins égale à celle d'usine. Si le programme plante, le PC accélère donc son ventilateur tout seul quand il chauffe.
- Sans température ou sans vitesse de ventilateur pendant 5 secondes, ou si le ventilateur ne suit pas, il s'arrête et remet le mode normal.
- L'ancienne limite du processeur est sauvegardée avant tout changement, puis remise à l'arrêt, à la désinstallation, ou au démarrage suivant après un plantage.
- Si le PC s'éteint dans la minute qui suit l'activation, le réglage n'est pas repris au démarrage.

Seulement sur les Legion Pro 5 16ARX8 (82WM) et Legion Pro 7 16ARX8H (82WS) : une table de ventilation mal comprise par le PC peut l'éteindre, et seul le format de ces modèles est [documenté par LenovoLegionLinux](https://github.com/johnfanv2/LenovoLegionLinux/blob/main/docs/FEATURES_AND_TESTING.md).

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
dotnet test tests
```

Une nouvelle version est publiée automatiquement quand `<Version>` change dans `src/LenovoPowerSwitch.csproj` sur `main`.

Projet indépendant, sans lien avec Lenovo. Licence MIT.
