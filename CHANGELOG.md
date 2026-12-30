# Changelog

## [1.13.0] - 2026-12-31

- La limite de FPS quitte LenovoPowerSwitch : elle est maintenant dans [QuickFPS](https://github.com/BinaryRulez/QuickFPS/releases/latest), avec ton réglage.
- Les limites laissées par les versions 1.10 à 1.12 (RTSS, pilote NVIDIA) sont enlevées, sauf si QuickFPS a déjà pris le relais. RTSS reste installé.
- « Optimiser » prévient QuickFPS, qui suspend sa limite pendant les mesures.

## [1.12.2] - 2026-12-30

- Limite de FPS : juste après l'installation ou l'ouverture de RTSS, elle agit aussi sur un jeu déjà ouvert, sans toucher au nombre.

## [1.12.1] - 2026-12-30

- Limite de FPS : la ligne sous le bouton dit toujours si RTSS est installé ou non.
- Plus aucun lien vers un site. Si l'installation de RTSS échoue, LenovoPowerSwitch garde ta demande et réessaie tout seul.

## [1.12.0] - 2026-12-30

- Limite de FPS : c'est maintenant RTSS, le limiteur de MSI Afterburner, qui l'applique. Les FPS sont stables, et la limite s'active, change et s'enlève en pleine partie, sans relancer le jeu. La carte graphique n'est plus ralentie.
- S'il manque, LenovoPowerSwitch télécharge et installe RTSS tout seul quand tu actives la limite, puis le lance. Si le site de RTSS est en panne, il réessaie tout seul toutes les 5 minutes.
- La limite réglée dans le pilote NVIDIA par les versions 1.10 et 1.11 est enlevée.

## [1.11.0] - 2026-12-29

- Limite de FPS : elle agit aussi sur un jeu déjà ouvert, en quelques secondes. Le programme ralentit la carte graphique jusqu'au nombre choisi, et lui rend sa vitesse dès que le jeu en a besoin. Rien n'est ajouté au jeu.
- Pour les jeux lancés ensuite, la limite du pilote NVIDIA, plus régulière, reste utilisée.

## [1.10.1] - 2026-12-29

- Limite de FPS : la fenêtre dit tout de suite qu'un jeu déjà ouvert doit être relancé. Il ne lit la limite qu'à son démarrage.

## [1.10.0] - 2026-12-29

- Limite de FPS, sous les températures et le ventilateur : un interrupteur et une case pour le nombre, de 20 à 500. Elle vaut pour tous les jeux et tous les modes. C'est le pilote NVIDIA qui l'applique : rien n'est ajouté au jeu.
- La fenêtre indique si le jeu respecte la limite, ou s'il faut le relancer.
- « Optimiser » suspend la limite pendant ses mesures, puis la remet.

## [1.9.1] - 2026-12-28

- « Remettre en marche » : l'optimisation reste active, même jeu fermé, programme relancé ou PC sur batterie un moment. Un second clic enlève la marque sans changer les réglages. Elle se désactive si un réglage ou le mode change, ou si un autre jeu déjà optimisé passe au premier plan.
- Curseurs : la valeur et les FPS estimés suivent en temps réel pendant le mouvement.

## [1.9.0] - 2026-12-28

- Historique : la case « Seulement le jeu en cours » masque les optimisations des autres jeux. Sans jeu ouvert, tout s'affiche. Le choix est gardé.

## [1.8.0] - 2026-12-28

- Historique : l'étoile met une optimisation en favori. Elle reste en haut de la liste, avec un cadre doré.
- Historique : la croix supprime une optimisation, après un second clic de confirmation. Le réglage en cours ne change pas.

## [1.7.0] - 2026-12-28

- Température maximale en option, à cocher dans Perso : ni le processeur ni la carte graphique ne doivent la dépasser. « Optimiser » cherche alors le plus de FPS avec ce ventilateur et cette température.
- Son prix en FPS s'affiche à côté, estimé avant tout essai quand le jeu a déjà été optimisé, puis mesuré.
- Température impossible dans le jeu : il trouve la plus basse que le PC tient, puis le plus de FPS.
- L'historique affiche les températures mesurées et la température choisie.

## [1.6.0] - 2026-12-28

- Historique des optimisations, à droite de la fenêtre : jeu, date, FPS et ventilateur de chacune. Chaque optimisation peut recevoir un nom et être remise en marche en un clic.
- Les résultats encore enregistrés par les versions précédentes y figurent.

## [1.5.2] - 2026-12-28

- « Optimiser » : quand la vitesse choisie est impossible dans le jeu, il trouve la plus basse que le PC tient, puis le plus de FPS à cette vitesse. Avant, il gardait le réglage le plus lent.
- Pendant le jeu, Perso ne sacrifie plus de FPS pour une vitesse impossible à tenir.
- « Suspendu : le PC est trop chaud » ne reste plus affiché après un pic de chaleur.

## [1.5.1] - 2026-12-28

- « Optimiser » affiche son avancement au-dessus du jeu, en haut à droite : étape, pourcentage, temps restant, FPS et ventilateur, puis le résultat pendant 30 secondes. Les clics passent au travers.
- Une mise à jour ne peut plus couper une optimisation en cours.

## [1.5.0] - 2026-12-28

- « Optimiser », dans Perso : le programme cherche le plus de FPS pour le ventilateur choisi. Il montre l'effet de chaque réglage sur les FPS et la température, et enregistre le résultat pour chaque jeu.
- Plafond du ventilateur à 3 700 tr/min, sans Lenovo Vantage. Le programme vérifie que le PC l'accepte, et le dit sinon.
- Perso tient le ventilateur avec la fréquence de la carte graphique et les puissances du processeur. La limite de fréquence de Windows, que le Legion ne respecte pas, n'est plus utilisée.
- Nouveaux curseurs : fréquence de la carte graphique, température maximale du processeur.
- ECO, Équilibré et Performance n'ont plus de bouton « Activer » : ce sont les modes d'usine.
- « ECO Test » est retiré.

## [1.4.2] - 2026-12-27

- Version intermédiaire : nouveau mode « ECO Test ». Il cherche si le PC peut garder la ventilation du mode ECO quand on change d'autres réglages.
- Test 1, dans une scène lourde : puissances d'Équilibré en restant en ECO, réglages un par un, limites de fréquence de la carte graphique et du processeur, puis comparaison avec Équilibré et le mode personnalisé.
- Test 2, dans une scène légère : d'où vient le limiteur à 60 FPS du mode ECO, et peut-on s'en passer. Les services Lenovo sont arrêtés pendant une minute environ, puis relancés.
- Le résultat est un texte à copier. À la fin, ou en cas d'arrêt, les valeurs d'usine d'ECO sont remises.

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
