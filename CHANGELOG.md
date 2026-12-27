# Changelog

## [1.5.0] - 2026-12-27

- Nouveau mode « Auto », avec une icône L bleue. Tu choisis seulement la vitesse maximale du ventilateur. « Optimiser » essaie les réglages pendant que le jeu reste sur une scène fixe, et garde ceux qui donnent le plus de FPS.
- Les FPS du jeu sont lus directement, sans rien ajouter au jeu.
- La fréquence maximale de la carte graphique (pilote NVIDIA) fait partie des réglages essayés, avec la fréquence du processeur et les puissances.
- La fenêtre montre l'avancement, la corrélation de chaque réglage avec les FPS, et les FPS mesurés selon la vitesse du ventilateur.
- Chaque jeu a ses réglages, enregistrés et repris tout seuls.
- Auto reste toujours dans le vrai mode ECO ou Équilibré, avec sa ventilation d'origine. « Sur mesure » et « Perso » utilisent le mode personnalisé du PC, dont la ventilation est plus forte : la fenêtre le dit maintenant.
- Le texte « °C à ne pas dépasser » est remplacé par la vraie raison : un ventilateur plus rapide que demandé.

## [1.4.1] - 2026-12-27

- Perso : les trois puissances qui suivaient le mode copié sans être affichées ont maintenant leur curseur : marge de la carte graphique sur secteur, puissance cédée au processeur, pic du processeur. Des valeurs identiques donnent donc le même réglage, quel que soit le mode copié.
- Le bouton « Copier » d'un mode prend sa couleur quand toutes les puissances sont identiques à ce mode.

## [1.4.0] - 2026-12-27

- Nouveau mode « Perso », avec une icône L violette. Un bouton copie les puissances d'ECO, d'Équilibré ou de Performance, puis tu les règles : carte graphique, processeur, températures maximales.
- En Perso, le programme baisse et remonte seul la puissance de la carte graphique pour tenir la vitesse du ventilateur, sans dépasser ton réglage.
- La fenêtre montre les puissances d'usine de chaque mode, et si le PC a bien gardé les valeurs demandées.
- La consommation réelle de la carte graphique s'affiche (cartes NVIDIA).
- Si un autre logiciel change une puissance, elle est remise en place.

## [1.3.0] - 2026-12-27

- « Sur mesure » dans chaque mode : ECO, Équilibré et Performance. L'activation garde le mode en cours, avec sa puissance et la couleur de son icône.
- Chaque mode garde ses propres réglages de ventilateur et de température.
- Dans le menu du clic droit, un clic active ou désactive le réglage du mode en cours.

## [1.2.0] - 2026-12-27

- « Performance sur mesure » : tu choisis une vitesse de ventilateur et une température maximale du processeur. Le programme cherche en continu la fréquence la plus haute qui respecte les deux.
- La fenêtre montre les limites appliquées et ce qui les impose : fréquence, ventilateur, puissance.
- La vitesse du ventilateur s'affiche à côté des températures.
- Disponible sur les Legion Pro 5 16ARX8 et Legion Pro 7 16ARX8H. Sur les autres PC, rien ne change.

## [1.1.0] - 2026-12-27

- « Rechercher une mise à jour » dans le menu du clic droit.
- Un clic sur la notification installe la mise à jour trouvée.
- Pas eu le temps de cliquer ? « Installer la mise à jour x.y.z » reste dans le menu du clic droit, à côté de « Rechercher une mise à jour ».
- Si la mise à jour a été retirée entre-temps, un message le dit et l'entrée disparaît du menu.

## [1.0.0] - 2026-12-27

- Icône L près de l'horloge : verte en ECO, orange en Équilibré, rouge en Performance.
- Les trois modes en un clic dans la fenêtre, et directement dans le menu du clic droit.
- Températures du processeur et de la carte graphique.
- Suit les changements faits avec Fn+Q ou Lenovo Vantage.
- Démarre avec Windows, sans nouvelle demande d'autorisation.
