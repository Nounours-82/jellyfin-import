<img src="logo.png" width="72" alt="">

# Import pour Jellyfin

Import classe les films et les épisodes déposés dans un dossier du NAS. Avant chaque transfert, l’administrateur peut vérifier les titres, les catégories et les chemins proposés. L’extension signale les conflits, suit l’avancement du lot en arrière-plan et demande une analyse de la médiathèque à la fin.

**Version 1.3.8 · Pour Jellyfin 12.4.0 · Interface en français**

Dans l’aperçu avec TMDb activé, utilisez **Choisir une fiche TMDb** ou **Modifier TMDb** pour saisir un numéro ou coller le lien du film ou de la série. Vérifiez la nouvelle destination avant d’importer. Pour les séries, indiquez la fiche globale de la série. Choisissez un épisode ou tous les épisodes du lot portant le même titre dans leur nom de fichier, toutes saisons confondues. Une correction groupée remplace les corrections individuelles de cette série. Les corrections disparaissent à la prochaine analyse.

| Fonction | Comportement |
| --- | --- |
| Identification | Lecture des noms de fichiers ou recherche facultative des titres français avec le fournisseur TMDb de Jellyfin |
| Classement | Films, saisons de séries, films d’animation japonais et autres films d’animation |
| Transfert | Copie vérifiée par défaut, déplacement natif sous Linux lorsque le stockage le permet |
| Suivi | Progression du lot et de chaque fichier, filtre des erreurs et liens vers les fiches TMDb |

## Installer depuis le catalogue Jellyfin

1. Dans le tableau de bord administrateur, ouvrir **Extensions → Dépôts**, puis ajouter un dépôt nommé **Import**.
2. Coller cette adresse dans le champ URL et enregistrer.

```text
https://raw.githubusercontent.com/Nounours-82/jellyfin-import/main/manifest.json
```

3. Ouvrir le **Catalogue**, sélectionner **Import** de **Nounours-82**, puis installer l’extension.
4. Redémarrer Jellyfin et ouvrir **Import** dans le tableau de bord.

Si Import est déjà installé manuellement, ajouter simplement le dépôt pour accéder aux prochaines versions. Éviter d’installer deux exemplaires de la même extension.

### Installation manuelle

Télécharger [Import-1.3.8.zip](https://github.com/Nounours-82/jellyfin-import/releases/download/v1.3.8/Import-1.3.8.zip), le décompresser dans un nouveau sous-dossier `NasImport` du répertoire des extensions de Jellyfin et redémarrer le serveur. La DLL et `meta.json` doivent être directement dans ce sous-dossier.

## Premier import

1. Ouvrir Import dans le tableau de bord administrateur. Sélectionner trois dossiers existants et séparés. Exemple sous Docker, monter les partages dans le conteneur et saisir /nas/import, /nas/films et /nas/series. Sous Windows, utiliser les chemins UNC accessibles au compte du service. Éviter les alias vers le même stockage et les liens.
2. Déclarer les deux destinations dans Jellyfin comme bibliothèques Films et Séries. Le dossier d'import doit rester hors des bibliothèques. Accorder au service la lecture de la source et l'écriture des destinations. Le déplacement nécessite en plus le droit de supprimer les sources.
3. Cliquer sur **Enregistrer et analyser**. Relire chaque destination. Les lignes « Prêt » sont cochées par défaut. Décocher les fichiers à laisser sur place ou utiliser **Tout décocher** pour choisir les fichiers un par un. Les commandes de sélection concernent aussi les lignes masquées par le filtre. Les fichiers déjà présents sont exclus. En cas de conflit entre copies du lot, cocher une seule version ou les laisser toutes décochées. Commencer en copie avec un petit lot. La page peut être fermée pendant le transfert. Rouvrez Import pour retrouver le suivi. Après le transfert, **Valider et fermer** efface uniquement le bilan du serveur. Un lot entièrement réussi ne réapparaît pas à la réouverture. Les alertes restent visibles jusqu’à validation, lancement du lot suivant ou redémarrage. Après redémarrage, refaire une analyse. La progression pondère les fichiers par taille. Un déplacement natif avance par fichier. Une copie comprend trois étapes (écriture et deux relectures). Les erreurs comptent comme fichiers traités et sont signalées dans le bilan. Une analyse Jellyfin est demandée après transfert.

## Règles et limites

- Dune.2021.1080p.mkv → Dune (2021)/Dune (2021).mkv
- Dark.S1E2.mp4 → Dark/Saison 01/Dark - S01E02.mp4
- Analyse récursive manuelle des vidéos mkv, mp4, avi, m4v, mov, ts, webm, mpg et mpeg. Sans TMDb, le titre vient uniquement du nom du fichier. Les suffixes techniques sont retirés. Vérifier particulièrement les titres contenant des années et les épisodes multiples.
- Les fichiers cachés, liens rencontrés pendant le parcours et fichiers annexes sont ignorés. Les sous-titres externes, affiches et NFO restent à la source.
- Les vidéos vides ou modifiées depuis moins de cinq minutes, les noms non reconnus et les conflits non résolus sont bloqués. Déposer uniquement des fichiers terminés dans un dossier de confiance. Ne pas modifier les fichiers pendant l'import.
- Pour supprimer définitivement une copie inutile, ouvrez une ligne « Déjà présent » ou « Conflit » et choisissez **Supprimer le fichier source**. Vérifiez le chemin avant de confirmer. La suppression est immédiate et définitive, même en mode copie. Les contenus ne sont pas comparés. Deux éditions différentes peuvent être signalées comme doublons. L’aperçu est recalculé après suppression.
- Après déplacement ou suppression, les sous-dossiers sources devenus vides sont retirés. La racine d’import et tout dossier contenant encore un fichier sont conservés.
- En mode déplacement sous Linux, l’extension tente un renommage sans écrasement, puis un lien physique si le montage ne prend pas en charge le renommage protégé. Le NAS crée alors le nouveau nom du même fichier. L’extension contrôle les chemins, la taille et la date avant de supprimer l’ancien nom, sans transférer les données ni recalculer leur empreinte. Les permissions du fichier sont conservées. Une interruption peut laisser les deux noms. Le détail de chaque vidéo indique la méthode utilisée.
- En mode copie ou si les volumes diffèrent ou ne permettent pas cette optimisation, copie temporaire dans la destination, relecture et comparaison SHA-256, puis publication sans écrasement. En déplacement, suppression de la source ensuite. Une erreur de suppression peut laisser les deux copies. Après une interruption, contrôler les deux dossiers et les éventuels fichiers .part avant de reprendre. Une copie déjà publiée ne sera pas supprimée de la source lors d'un second passage en déplacement.
- Un seul aperçu actif pour le serveur. Les gros lots peuvent dépasser le délai du proxy HTTP. En cas de coupure, refaire un aperçu.

## Format Jellyfin Organizer

Activez TMDb pour appliquer le rangement d’Organizer dès le transfert. L’aperçu indique le chemin final. Aucune installation d’Organizer ni tâche supplémentaire n’est nécessaire.

- Film, animé ou dessin animé — `Dune (2021) [tmdbid-438631]/Dune (2021).mkv`
- Série — `Dark (2017) [tmdbid-70523]/Saison 01/Dark - S01E02.mp4`
- Les épisodes spéciaux utilisent `Saison 00`. Une série sans année vérifiable reste à confirmer.
- Sans TMDb, les exemples de classement par nom ci-dessus s’appliquent. Les anciens fichiers restent en place. Import vérifie aussi les anciens chemins pour éviter de les recopier.

## Identification via TMDb

Dans « Dossiers et mode d’import », renseigner les deux destinations supplémentaires et activer TMDb. Les cinq dossiers doivent être distincts et non imbriqués. Le fournisseur TheMovieDb de Jellyfin reçoit le titre et, pour les films, l’année. La recherche demande les métadonnées en français. Si la traduction manque, le fournisseur peut retourner le titre original. Cliquer sur une ligne pour consulter la fiche TMDb.

- Les films du genre Animation de langue originale japonaise ou produits au Japon vont dans Animé. Les autres films du genre Animation vont dans Dessin Animé.
- Les autres films restent dans Films. Toutes les séries vont dans Séries, avec une catégorie indiquant les séries animées. L’identification porte sur la série, pas sur la validité de chaque épisode ou saison.
- La comparaison des titres français et originaux ignore la ponctuation, la casse et les accents. L’année des films doit correspondre. Les correspondances multiples, absentes ou insuffisamment documentées sont bloquées. Préciser le titre ou désactiver TMDb pour revenir au classement par nom.
- La confirmation vérifie de nouveau le plan. Si un nom ou une destination change, refaire l’analyse. Sans TMDb, le contrôle se limite aux chemins de destination.

## Doublons avec TMDb

Import consulte les fiches Jellyfin et les dossiers portant `[tmdbid-…]` dans les destinations configurées. La confirmation relance ces contrôles. Les fichiers déjà à leur chemin attendu sont signalés directement.

- Pour les films, la recherche couvre Films, Animé et Dessin Animé. Une autre extension ou un titre différent ne suffit plus à créer une seconde copie. Dans un dossier identifié mais pas encore indexé, une vidéo unique hors annexes reconnues est considérée comme le film. Vérifiez le chemin avant toute suppression.
- Pour les séries, Import réutilise le dossier identifié directement sous la racine Séries. Il reconnaît `S01`, `Season 01` et `Saison 01`. Une saison absente est créée au format `Saison 02`. Le contrôle des épisodes utilise le numéro `SxxEyy` dans le nom des vidéos à la racine de la série et dans la saison correspondante.
- Dans un même lot, deux films de même identifiant ou deux épisodes de même série, saison et numéro sont en conflit, quelle que soit leur extension. Les emplacements ambigus sont bloqués. Un média non indexé sans identifiant dans son dossier peut échapper au contrôle si son chemin a changé.

## Développement

Avec le SDK .NET 10, exécuter `dotnet build -c Release` puis `dotnet run --project tests`. Le script `package.ps1` prépare le ZIP et le manifeste dans le dossier du projet. Publier le ZIP en pièce jointe de la version GitHub correspondante avant de mettre à jour le manifeste sur `main`.
