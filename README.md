# LenovoPowerSwitch

Change le mode de performance d'un PC portable Lenovo Legion depuis la zone de notification de Windows, sans ouvrir Lenovo Vantage.

| Icône | Mode | Dans Lenovo Vantage |
|---|---|---|
| **L** sur fond vert | ECO | Mode silencieux |
| **L** sur fond orange | Équilibré | Mode équilibré |
| **L** sur fond rouge | Performance | Mode de performance |
| **L** sur fond violet | Perso | Mode personnalisé |
| **L** sur fond bleu | Auto | Mode silencieux ou équilibré |

L'icône est grise si le mode est illisible, ou personnalisé par un autre logiciel.

- **Clic droit** sur l'icône : les modes sont directement dans le menu.
- **Clic gauche** : la fenêtre, avec les modes et les températures du processeur et de la carte graphique.
- L'icône suit aussi les changements faits avec Fn+Q ou Lenovo Vantage, en 2 secondes environ.
- Comme dans Lenovo Vantage, le mode Performance n'est proposé que sur secteur.

## Auto

Les meilleurs FPS pour une vitesse de ventilateur, jeu par jeu.

1. Choisis « Auto » et la vitesse maximale du ventilateur.
2. Dans le jeu, enlève V-Sync et la limite de FPS, puis reste sur une scène fixe.
3. Clique sur « Optimiser » et reviens dans le jeu. Compte 10 à 20 minutes. Si tu passes à une autre fenêtre, l'essai attend ton retour.

Ce que fait le programme :

- **Base** : il compare ECO, ECO avec les puissances d'Équilibré, et Équilibré. Il garde ECO si le PC consomme vraiment plus ou gagne des FPS avec ces puissances, sinon il part d'Équilibré. Il ne passe jamais dans le mode personnalisé, dont la ventilation est plus forte.
- **Effet de chaque réglage** : puissance, fréquence de la carte graphique, fréquence du processeur. Chacun est essayé seul à plusieurs valeurs, avec des mesures de référence entre les essais. La corrélation va de 0 (aucun lien avec les FPS) à 1.
- **Recherche** : pour un nombre de FPS visé, chaque réglage descend aussi bas qu'il peut sans les réduire. Le programme tient ces réglages jusqu'à ce que la température soit stable, puis vise plus haut ou plus bas selon le ventilateur.
- **En jeu** : les réglages reviennent dès que le jeu est au premier plan. Si une scène chauffe plus, ils baissent un peu, puis remontent.

Pas assez de FPS ? Monte le ventilateur, ou baisse la qualité graphique, puis clique de nouveau sur « Optimiser ». Si les FPS de départ ont changé, tout est mesuré de nouveau.

## Sur mesure

À droite de la fenêtre, ou dans le menu du clic droit : une vitesse de ventilateur et une température maximale du processeur, tenues toutes les deux. Cela marche dans les trois modes, et chaque mode garde ses propres réglages. Le programme baisse ou relève la fréquence maximale du processeur, par pas de 0,1 GHz, pour garder la meilleure vitesse possible. La fenêtre indique la limite en place et ce qui l'impose.

- **Ventilateur** : il tourne au moins à la vitesse choisie. S'il accélère, le processeur est ralenti jusqu'à ce qu'il revienne. Si c'est la carte graphique qui chauffe, cela peut ne pas suffire : la fenêtre le dit.
- **Puissance** : celle du mode en cours. Le PC ne laisse régler son ventilateur que dans son mode « personnalisé » : le programme y passe et lui donne les limites de puissance du mode choisi.
- **Bruit** : la ventilation du mode « personnalisé » est plus forte que celle du mode normal, et le PC ne permet pas de la baisser. Pour un PC silencieux, préfère Auto.
- **Arrêter** : bouton « Désactiver », ou n'importe lequel des trois modes, ou Fn+Q. Sur batterie, le réglage est en pause.

## Perso

Un quatrième mode, avec tes propres puissances. « Copier » reprend celles d'ECO, d'Équilibré ou de Performance, puis chaque curseur se règle dans la plage que le PC autorise :

- **Carte graphique** : puissance, température maximale, Dynamic Boost, marge sur secteur, puissance cédée au processeur.
- **Processeur** : puissance en jeu (quand la carte graphique travaille), seul, en pointe et en pic.

Le programme tient aussi la vitesse du ventilateur en jeu. S'il accélère trop, la carte graphique perd jusqu'à la moitié de sa marge, par pas de 5 W. Ensuite le processeur ralentit, et la carte graphique ne descend au minimum qu'en dernier. La puissance remonte quand le ventilateur le permet, sans dépasser ton réglage.

Le bouton « Copier » d'un mode prend sa couleur quand toutes les puissances sont celles de ce mode. Perso peut quand même être plus lent que le mode d'origine : il tient aussi le ventilateur et la température du processeur.

« OK » à côté d'une valeur : le PC l'a gardée. « ≠ » : il en garde une autre. Lenovo Vantage peut les changer : ferme-le dans ce cas.

## Sécurités

- Le programme ne peut pas ralentir le ventilateur sous la courbe d'usine : la table envoyée est toujours au moins égale à celle d'usine. Si le programme plante, le PC accélère donc son ventilateur tout seul quand il chauffe.
- Sans température ou sans vitesse de ventilateur pendant 5 secondes, ou si le ventilateur ne suit pas, il s'arrête et remet le mode normal.
- L'ancienne limite du processeur est sauvegardée avant tout changement, puis remise à l'arrêt, à la désinstallation, ou au démarrage suivant après un plantage.
- La limite de la carte graphique est retirée à l'arrêt, à la désinstallation, ou au démarrage suivant après un plantage. Un redémarrage de Windows l'enlève aussi.
- Si le PC s'éteint pendant l'essai d'ECO avec plus de puissance, cet essai n'est plus jamais refait.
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
