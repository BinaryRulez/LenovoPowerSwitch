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

## Limite de FPS

Sous les températures : un interrupteur, et une case pour le nombre d'images par seconde, de 20 à 500. Elle vaut pour tous les jeux, dans tous les modes. Moins de FPS que le PC ne peut en faire : il chauffe moins et fait moins de bruit.

C'est [RTSS](https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download) (RivaTuner Statistics Server), le limiteur de MSI Afterburner, qui l'applique : elle s'active, change et s'enlève en pleine partie. S'il manque, LenovoPowerSwitch le télécharge depuis le miroir de Guru3D, vérifie le fichier et l'installe quand tu actives la limite. RTSS doit rester ouvert ; LenovoPowerSwitch le lance aussi. Il reste installé si tu retires LenovoPowerSwitch. C'est son profil global qui est réglé : un jeu qui a son propre profil dans RTSS garde sa limite.

RTSS charge un petit module dans les jeux. Certains jeux en ligne avec anti-triche peuvent le bloquer, ou refuser de se connecter : dans ce cas, ferme RTSS.

« Optimiser » suspend la limite pendant ses mesures, puis la remet.

## Perso

Un quatrième mode, avec une seule cible : la vitesse du ventilateur.

- **Ventilateur** : il garde la vitesse choisie. Il dépend des températures : quand la carte graphique ou le processeur approche de celle qui le ferait accélérer, le programme lui donne un peu moins de puissance, puis la rend dès que possible. La fenêtre dit ce qui est ralenti.
- **Jamais plus de 3 700 tr/min** : le plafond est écrit dans le PC, puis relu. Si le Legion le refuse, la fenêtre le dit, et le programme reste en dessous en baissant la puissance.
- **Copier** : reprend les puissances d'ECO, d'Équilibré ou de Performance. Chaque curseur se règle ensuite dans la plage que le PC autorise. « ≠ » à côté d'une valeur : le PC en garde une autre, sans doute à cause de Lenovo Vantage.

ECO, Équilibré et Performance restent les modes d'usine. La fenêtre montre leurs valeurs.

## Optimiser

Le programme cherche le plus de FPS pour le ventilateur choisi, dans ton jeu.

1. Dans le jeu, enlève V-Sync et la limite de FPS, et reste sur une scène fixe.
2. Dans Perso, choisis le ventilateur, puis clique sur « Optimiser ».
3. Reviens dans le jeu et n'y touche plus. L'avancement s'affiche en haut à droite de l'écran, puis le résultat, après 15 à 20 minutes environ.

L'avancement ne peut pas s'afficher sur un vrai plein écran exclusif : choisis « fenêtre sans bordure » dans le jeu.

Il change un réglage à la fois et mesure son effet sur les FPS et la température : ces effets s'affichent à côté des curseurs. Il en déduit les meilleures valeurs, les essaie jusqu'à ce que les températures soient stables, corrige, et recommence. Si tu quittes le jeu, il attend.

Si la vitesse choisie est impossible dans ce jeu, même au minimum, il cherche le plus de FPS à la vitesse la plus basse que le PC peut tenir, et l'indique.

Le résultat est enregistré pour ce jeu et ce ventilateur. Il revient tout seul quand le jeu est au premier plan, et reste après sa fermeture. Avec un autre ventilateur, une nouvelle optimisation est plus courte. Pas assez de FPS ? Monte le ventilateur, ou baisse la qualité graphique et optimise de nouveau.

### Température maximale

Coche « Pas plus de 80 °C » et choisis la valeur, de 60 à 95 °C. Elle vaut pour le processeur et la carte graphique. À côté s'affiche ce qu'elle coûte en FPS : une estimation si le jeu a déjà été optimisé avec ce ventilateur, une mesure après « Optimiser ».

### Historique

À droite de la fenêtre, chaque résultat d'« Optimiser » avec son jeu, sa date, ses FPS et la vitesse du ventilateur. Écris un nom, puis Entrée. « Remettre en marche » reprend ses réglages, son ventilateur et sa température. Elle reste active, même jeu fermé, jusqu'à un changement de réglage ou de mode, ou jusqu'à ce qu'un autre jeu déjà optimisé passe au premier plan. Un second clic enlève la marque sans changer les réglages. L'étoile garde une optimisation en haut de la liste, avec un cadre doré. La croix la supprime, après un second clic. « Seulement le jeu en cours » masque les autres jeux ; sans jeu ouvert, tout s'affiche.

## Sécurités

- La table du ventilateur ne descend jamais sous la courbe d'usine, sauf pour le plafond, qui ne change que ses deux derniers paliers. Le PC accélère donc son ventilateur tout seul quand il chauffe, jusqu'au plafond s'il y en a un.
- Avec le plafond, le programme surveille la chaleur : il baisse les puissances, et rend la courbe d'usine si cela ne suffit pas.
- Si le programme est arrêté de force, une deuxième copie, qui ne fait qu'attendre, remet la courbe et le mode d'usine.
- Sans température ou sans vitesse de ventilateur pendant 5 secondes, ou si le ventilateur ne suit pas, Perso s'arrête et remet le mode d'usine.
- Si le PC s'éteint pendant une optimisation ou dans la minute qui suit un changement, Perso n'est pas repris au démarrage.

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

Le mode est lu et changé par `GetSmartFanMode` et `SetSmartFanMode`, l'interface [décrite dans la documentation du noyau Linux](https://docs.kernel.org/wmi/devices/lenovo-wmi-gamezone.html). Windows la réserve aux administrateurs : l'exe est donc installé dans `Program Files` et lancé par une tâche planifiée. Il n'accède à Internet que pour « Rechercher une mise à jour » et l'installer, depuis GitHub, et pour installer RTSS avec la première limite de FPS.

## Compiler

```
dotnet build src -c Release
dotnet test tests
```

Une nouvelle version est publiée automatiquement quand `<Version>` change dans `src/LenovoPowerSwitch.csproj` sur `main`.

Projet indépendant, sans lien avec Lenovo. Licence MIT.
