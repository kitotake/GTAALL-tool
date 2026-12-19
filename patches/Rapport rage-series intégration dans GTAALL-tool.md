# Rapport rage-series : intégration dans GTAALL-tool

Analyse statique du 6 décembre 2026, faite uniquement à partir du fichier rage-series.mbox. Je n'ai eu accès ni au dépôt, ni à un SDK .NET, ni à une archive RPF9 réelle.

## 1. Ce que j'ai pu faire, et ce que je n'ai pas pu faire

| Étape demandée | Résultat | Raison |
| --- | --- | --- |
| Cloner GTAALL-tool | Impossible | Pas de réseau dans mon environnement (github.com ne se résout pas) ; la page GitHub refuse la lecture automatisée |
| Vérifier l'état Git, créer une branche | Non fait | Pas de dépôt. Procédure à exécuter chez vous en section 6 |
| Appliquer les 5 patchs | Non fait | Idem. J'ai vérifié leurs dépendances d'après le contenu du mbox |
| Compiler, lancer les tests | Non fait | dotnet absent. **Aucun test n'a été exécuté par moi.** |
| Tester sur de vraies archives GTA VI | Impossible | Aucun échantillon disponible |
| Lire le code des patchs | Fait | 5 patchs lus ; le code non-test des patchs 1 à 4 relu en détail |

Les patchs sont signés « Claude ». Je les relis comme du code tiers : cela ne vaut pas garantie de correction.

## 2. Matrice de statut par fonctionnalité

Légende. **Implémenté** : présent dans les patchs. **Compilé** : je n'ai pu compiler aucun élément, donc « non vérifié ici ». **Testé synthétiquement** : d'après les messages de commit, non rejoué par moi. **Vérifié sur fichier GTA** : jamais, pour aucune fonctionnalité.

| Fonctionnalité | Implémenté | Compilé | Testé synthétiquement | Vérifié sur fichier GTA |
| --- | --- | --- | --- | --- |
| Cache d'index non fatal (P9-7) | Oui (patch 2) | Non vérifié | Oui, 20 vérifications annoncées | Non |
| Message « toc\_end hors du fichier » (P9-9) | Oui (patch 2) | Non vérifié | Oui | Non |
| Avertissement de couverture et sous-archives 9FPR (P9-3, P9-5) | Oui (patch 3) | Non vérifié | Oui, 11 vérifications annoncées | Non |
| Règles de jointure visibles, index v3 (P9-4) | Oui (patch 4) | Non vérifié | Oui | Non |
| Nom interne des ressources (P9-1, P9-8) | Oui (patch 4) | Non vérifié | Oui, 14 cas de noms annoncés | Non, offset +0xA8 issu d'une description tierce |
| RagePointer 0x5…/0x6… | Oui (patch 1) | Non vérifié | Oui | Non, disposition issue d'une description tierce |
| Rpf9EntryStreams (relecture flux par flux) | Oui (patch 1) | Non vérifié | Oui | Non |
| RageResourceSplitter (pages système et graphique) | Oui (patch 1) | Non vérifié | Oui, mais sans données ressemblant à des pointeurs | Non |
| Rapport de conformité sur archive réelle (P9-10) | Oui (patch 5) | Non vérifié | Oui, sur archives synthétiques | Non : il attend GTAALL\_SAMPLES\_DIR |
| Identification d'une entrée comme ressource RAGE | Partiel : classification EntryKind déjà dans l'indexeur, nom interne ajouté | Non vérifié | Partiel | Non |
| Transmission des pages à un décodeur de modèles | **Absent** | - | - | - |
| Conversion vers MeshData | **Absent** | - | - | - |
| Explorateur RPF9 vers visionneuse 3D | **Absent** | - | - | - |
| LOD, textures, matériaux, squelettes, animations (GTA VI) | **Absent** | - | - | - |

## 3. Intégration dans l'architecture : ce qui existe et ce qui reste à développer

**Ce que je peux affirmer d'après les patchs.** Le projet GtaAll.Rage ne référence que GtaAll.Archives. Il n'est référencé que par le projet de tests (une ligne ajoutée dans GtaAll.Viewer.Tests.csproj). Ni l'application de visionneuse, ni GtaAll.Models ne le référencent. Le mot MeshData n'apparaît dans aucun des cinq patchs. **Conséquence : en l'état, GtaAll.Rage est un système isolé, exercé seulement par des tests.** Votre crainte est fondée.

**Comment une entrée RPF9 est reconnue comme ressource RAGE.**

- Existant, vu dans le contexte des patchs : l'indexeur classe chaque entrée (EntryKind : Bin, Resource, RageObj, Awc). Une ressource est repérée par la signature 0DRP à +0x10, un objet RAGE par un pointeur 0x5… à +8. La règle « 4 Kio + 0x10 » sert à détecter les ressources mal alignées.
- Ajouté par le patch 4 : le nom interne (pointeur à +0xA8 vers une chaîne de la forme nom.#dr) et le type interne (dr, td, ft…).
- Non visible : la méthode exacte qui calcule EntryKind. Je ne peux pas dire si elle sera réutilisée telle quelle ou doit être exposée.

**Comment les flux arrivent à un décodeur de modèles.** Rien ne le fait aujourd'hui. Le maillon disponible est Rpf9EntryStreams.Read (archive + entrée, puis liste de flux), suivi de RageResourceSplitter.Split (flux, puis pages système et graphique), suivi de RageResourcePages.TryRead (pointeur, puis octets). Aucun décodeur ne consomme RageResourcePages.

**Conversion vers MeshData.** Je ne peux pas confirmer que MeshData existe, ni où : le mot est absent des patchs. Les patchs montrent seulement qu'un projet GtaAll.Models existe et qu'une suite « Modèles 3D » (ModelTests) tourne dans Program.cs. À faire : lire GtaAll.Models avant d'écrire une ligne, puis écrire un adaptateur. Sens de dépendance conseillé : GtaAll.Rage référence GtaAll.Models, jamais l'inverse.

**Sélection dans l'explorateur et ouverture dans la visionneuse.**

- Existant : chaque entrée affichée par Rpf9Container est un ResourceItem avec Tag = Rpf9Entry. C'est le point d'accroche naturel, et le patch 4 y ajoute le nom interne et la règle de jointure dans le détail.
- À développer : une commande « ouvrir en 3D » pour les ResourceItem RPF9 de type ressource. Elle devra lire, découper et décoder hors du thread d'interface, avec annulation, afficher RageResourcePages.Notes à l'utilisateur et plafonner la mémoire.

## 4. Analyse technique approfondie

Gravité : élevée, moyenne ou faible. Chaque constat donne le fichier, la méthode et le cas précis.

### 4.1 Faux positifs de pointeurs : gravité élevée

**Fichier et méthode.** RageResourceSplitter.cs, SystemPageBuffer.Scan, CountPointersInto, puis Split (rupture sur count == 0).

**Constat.** Scan retient tout u32 aligné sur 4 octets dont le quartet haut est 5 ou 6, suivi d'un u32 nul. Ensuite Split classe le flux suivant comme « système » dès qu'**un seul** pointeur retenu vise sa zone. Or une valeur de données (hash de 32 bits, entier, compteur) suivie d'un remplissage nul est octet pour octet identique à un pointeur : aucune règle locale ne les distingue. Un u32 uniforme tombe dans 0x5… ou 0x6… une fois sur huit.

**Estimation (modèle, pas des mesures).** Je suppose N valeurs de données prises pour des pointeurs, avec des offsets uniformes sur 28 bits. La probabilité qu'au moins une tombe dans la zone d'un flux suivant de taille L vaut 1 - (1 - L / 2^28)^N.

| N candidats | L = 64 Kio | L = 1 Mio | L = 16 Mio |
| --- | --- | --- | --- |
| 10 | 0,2 % | 3,8 % | 47,6 % |
| 100 | 2,4 % | 32,4 % | 99,8 % |
| 1 000 | 21,7 % | 98,0 % | 100 % |
| 10 000 | 91,3 % | 100 % | 100 % |

Sur des octets purement aléatoires, il n'y a presque aucun candidat (il faut un mot haut nul). Le risque vient donc des données structurées. N est inconnu sans échantillon réel : c'est précisément ce que le test sur archive réelle doit mesurer.

**Pourquoi les tests actuels ne le voient pas.** Dans RageResourceTests, l'aide Make est conçue pour qu'aucun pointeur n'apparaisse par accident (« jamais quatre octets nuls de suite »). Le cas dangereux n'est donc jamais exercé.

**Atténuation existante.** Diagnose signale les pointeurs hors page, ce qui détecte une partie des mauvais découpages. Il ne les corrige pas.

**Pistes de durcissement.**

- Exiger plusieurs pointeurs distincts, ou une proportion minimale, plutôt qu'un seul.
- Recouper avec les pointeurs 0x6… : choisir, parmi les découpages possibles, celui qui minimise les pointeurs hors page.
- Privilégier toute information explicite de l'en-tête de ressource, si le format en a une. À ma connaissance, GTA V (RSC7) code les tailles de pages dans des flags d'en-tête ; je ne peux pas confirmer l'équivalent pour RPF9.
- Exposer dans l'interface que le découpage est heuristique (RageResourcePages.Mode le permet déjà).

### 4.2 Fiabilité de la séparation en pages : gravité élevée, non confirmée

**Constat.** Le découpeur traite chaque flux zlib comme un « flux RAGE ». Or le patch 4 montre que l'indexeur joint des flux quand « le flux précédent donnait exactement 64 Kio » (règle 1) : un fichier est donc probablement une suite de blocs compressés de 64 Kio, pas deux ou trois flux système/graphique. Si c'est le cas, l'unité du découpeur est fausse, et la granularité de 64 Kio aggrave le risque de 4.1 (colonne L = 64 Kio).

**Deuxième dépendance.** Rpf9EntryStreams relit les flux d'une entrée telle que l'indexeur l'a formée. Si la jointure heuristique a fusionné deux fichiers (le patch 4 le signale comme possible), le découpeur reçoit des flux de deux ressources.

**Conclusion.** Rien dans les patchs ne permet de trancher. **Seul un échantillon réel le peut** : nombre de flux par ressource, tailles, et cohérence des pointeurs. Tant que ce n'est pas fait, il faut traiter le découpage en pages comme une hypothèse.

### 4.3 Plafond de 64 Mio : gravité élevée

**Fichier et méthode.** Rpf9EntryStreams.Read : `buffer = new byte[(int)Math.Min(entry.CompressedSize + 16, 64 << 20)]`, puis `RandomAccess.Read` de `Math.Min(buffer.Length, EndOffset - position + 16)` octets.

**Cas précis.** Un **seul** flux dont la taille compressée dépasse 64 Mio est lu tronqué. TryInflate reçoit un flux incomplet et renvoie faux, d'où `InvalidDataException("Flux zlib invalide à 0x…")` : un message trompeur, qui accuse les données au lieu de signaler une limite. Une entrée de plus de 64 Mio faite de plusieurs flux plus petits n'est pas concernée.

**Plausibilité.** Le plafond d'inflation (MaxInflated, 256 Mio par flux) est quatre fois plus grand. Pour dépasser 64 Mio compressés avec moins de 256 Mio décompressés, il suffit d'un taux de compression inférieur à 4 pour 1, ce qui est courant pour des données de texture ou de vertex denses. Que cela existe dans GTA VI est inconnu.

**À vérifier dans le dépôt.** La valeur de DecodeWindow dans Rpf9Indexer (la fenêtre est agrandie ×8 « jusqu'à DecodeWindow »). Si elle est inférieure à 64 Mio, l'indexeur ne produira jamais une telle entrée et le vrai plafond est le sien.

**Correction suggérée.** Dimensionner le tampon sur la taille réelle du flux à lire, jusqu'à MaxInflated, ou utiliser un ZLibStream sur un flux borné. Et lever une exception explicite « flux compressé de plus de N Mio » plutôt que « zlib invalide ».

### 4.4 Lecture quadratique et absence d'arrêt anticipé : gravité moyenne

**Fichier et méthode.** Rpf9EntryStreams.Read, boucle `while (position < entry.EndOffset)`.

**Constat.** À chaque flux, la lecture couvre jusqu'à « octets restants + 16 » (au plus 64 Mio). Pour n flux, le volume lu croît comme n au carré. À titre d'ordre de grandeur : 10 000 flux avec un tampon de 64 Mio représentent environ 625 Gio de copies mémoire (pages disque en cache comprises). La comparaison avec `entry.StreamCount` n'a lieu qu'**après** la boucle : une archive qui contient bien plus de flux que l'index ne le dit est lue en entier avant d'être refusée.

**Correction suggérée.** Tester `streams.Count >= entry.StreamCount` dans la boucle et lire par fenêtres bornées qui avancent avec `position`.

**Garde manquante.** Si TryInflate renvoie vrai avec `used == 0` sur une position déjà alignée, `position` n'avance pas et la boucle ne se termine pas. Le contrat de ZlibInflater n'est pas visible ; une garde `used <= 0` coûte une ligne.

### 4.5 Mémoire, débordements numériques, index : gravité moyenne

**Débordements : rien trouvé.** J'ai vérifié les additions sensibles. `SystemPageBuffer.Append` teste `(long)Length + data.Length > MaxPageBytes` avant toute addition entière et avant `Array.Resize`, dont la cible est plafonnée à MaxPageBytes (1 Gio, sous la limite d'un tableau). `ConcatFrom` somme en `long`. `RageResourcePages.TryRead` calcule `(long)Offset + length`. `Scan` n'indexe que `i + 8 <= Length`. `ReadPageMapOffset` valide `Offset < system.Length`. Je n'ai pas trouvé de dépassement d'index dans ces méthodes.

**Allocation excessive : possible.** Pic mémoire théorique d'un cas extrême, en cumulant : liste de flux jusqu'à MaxTotal (2 Gio), tampon de la page système (jusqu'à 1 Gio), sa copie par ToArray (1 Gio), page graphique (1 Gio). Soit de l'ordre de **5 Gio** pour une seule ressource. Les plafonds sont individuellement raisonnables mais pas cumulés. Pour une visionneuse, un plafond global nettement plus bas et configurable est préférable.

**Listes de pointeurs non bornées.** `_systemPointers` et `_graphicsPointers` sont des `List<int>`. Dans un cas adversaire où une page de 1 Gio ne contiendrait que des pointeurs plausibles, la liste atteindrait environ 134 millions d'entrées (plus de 500 Mio avec le doublement de capacité). De plus `CountPointersInto` parcourt toute la liste à chaque flux chaîné : coût en nombre de flux fois nombre de pointeurs.

**Pointeur négatif.** `RagePointer.ToRaw` ne valide pas `Offset` : un offset supérieur à 0x0FFFFFFF produit une valeur qui n'est plus un pointeur système (par exemple 0x20000000 donne 0x70000000). Gravité faible, mais le constructeur public l'accepte.

### 4.6 Archive tronquée, flux incomplet, données corrompues, index périmé

**Bien géré (lecture du code).**

- Rpf9EntryStreams refuse une entrée dont EndOffset dépasse la taille du fichier, ou dont Offset est négatif, ou vide.
- Il refuse un nombre de flux ou une taille décompressée différents de l'index, avec un message qui parle d'index périmé.
- Il respecte l'annulation et refuse une entrée sans flux zlib (AWC).

**Lacunes.**

- *Troncature dans la zone de données.* Le patch 2 ne traite que `toc_end` hors du fichier, et seulement quand l'index est vide (Rpf9Container, calcul de `headerInconsistent`). Une archive tronquée au milieu des données donne un index plausible mais incomplet, sans avertissement propre, sauf si l'avertissement de couverture du patch 3 se déclenche (plus de 25 % d'octets non couverts).
- *Modification à tailles égales.* Rpf9EntryStreams ne la détecte pas ; la protection doit venir du cache d'index (comparaison de ArchiveLength et LastWriteTicks). Je n'ai pas vu l'appelant : à vérifier.
- *Données corrompues.* Savoir si le décodeur détecte une corruption (somme de contrôle Adler-32) dépend de ZlibInflater, que je n'ai pas. Les tests proposés mesurent ce comportement sans le supposer.
- *Signatures 9FPR comptées deux fois.* Le patch 3 place le test au début du corps de la boucle de balayage, dont les fenêtres sont agrandies ×8 quand un flux est tronqué par la fenêtre. Si une même frontière de 4 Kio est visitée deux fois, `nestedCount` la compte deux fois. À vérifier avec un test.

### 4.7 Compatibilité avec le dépôt

- **GtaAll.Rage.csproj ne déclare pas de TargetFramework.** Si aucun Directory.Build.props ne le fournit, la restauration ou la compilation échouera. À vérifier en premier.
- Rpf9EntryStreams utilise `GtaAll.Core.Formats` (Rpf9Entry, ZlibInflater) alors que le projet ne référence que GtaAll.Archives : cela ne fonctionne que si la référence à Core est transitive. À vérifier à la compilation.
- Le patch 4 suppose que la vérification de version d'un cache ancien se fait chez l'appelant de TryLoad : un cache v2 n'a pas JoinsByRule, reçoit la valeur par défaut de longueur 3 et passe donc la validation de TryLoad. Le message du patch annonce un test de migration ; à confirmer.
- Rpf9Header.Magic, Rpf9Header.Size, EntryKind, HeaderFieldDto et Rpf9Exporter.CopyEntryTo sont utilisés mais pas définis dans les patchs : ils doivent exister au commit de base.

## 5. Dépendances entre les 5 patchs

| Patch | Touche | Dépend de |
| --- | --- | --- |
| 1. GtaAll.Rage | sln, nouveau projet, csproj de tests, Program.cs, RageResourceTests | Aucun autre patch (mais Program.cs partage des lignes de contexte) |
| 2. Cache et toc\_end | Rpf9Index.cs, Rpf9Container.cs, Program.cs, nouveau Rpf9RobustnessTests | Aucun |
| 3. Couverture et 9FPR | Rpf9Indexer.cs, Rpf9RobustnessTests | Patch 2 (le fichier de tests y est créé) |
| 4. Index v3 | Rpf9Index.cs, Rpf9Indexer.cs, Rpf9Container.cs, Rpf9RobustnessTests, nouveau Rpf9EntryInfoTests | Patchs 2 et 3 (les hunks modifient des lignes qu'ils ont ajoutées) |
| 5. Conformité | Rpf9ConformanceTests, RageResourceTests, Program.cs | Patch 1 |

**Ordre à respecter : 1, 2, 3, 4, 5.** Les patchs 2 à 4 sont une chaîne. Le patch 5 exige le 1.

**Vérifier que votre base est celle des patchs.** Chaque patch porte les empreintes des fichiers avant modification. Pour le patch 1, la solution a l'empreinte 7495633 ; pour le patch 2, Rpf9Index.cs a l'empreinte ec20eb0. Comparez avec `git rev-parse HEAD:GtaAllTool.sln` et `git rev-parse HEAD:src/GtaAll.Archives/Formats/Rpf9Index.cs`. Si elles diffèrent, le dépôt a divergé de la base des patchs et `git am` demandera `--3way`.

## 6. Méthode Git à exécuter chez vous

1. `git status --porcelain` et `git stash list` : ne rien écraser ; s'il y a des modifications, les committer sur une autre branche ou les mettre de côté **avant**.
2. `git switch -c feature/rage-series` : jamais sur master.
3. Contrôler les empreintes de base (section 5).
4. `git apply --check` sur chaque patch, ou directement `git am --3way rage-series.mbox` ; en cas de conflit, `git am --abort` revient à l'état initial sans perte.
5. `dotnet build GtaAllTool.sln -c Release`, puis `dotnet run --project tests/GtaAll.Viewer.Tests`.
6. Ajouter RageHardeningTests.cs (fichier joint) et sa ligne dans Program.cs. Lancer une fois sans, une fois avec `GTAALL_HEAVY_TESTS=1`.
7. Pour le rapport de conformité : `GTAALL_SAMPLES_DIR` pointant vers un dossier contenant un .rpf RPF9 réel, et `GTAALL_REPORT_DIR` si vous voulez choisir où écrire.

Aucune de ces commandes n'a été exécutée par moi.

## 7. Tests proposés (fichier RageHardeningTests.cs)

Le fichier est écrit dans le style de la suite existante. **Il n'a été ni compilé ni exécuté** : des ajustements mineurs sont probables. Tout y est synthétique : ces tests ne prouvent **aucune** compatibilité avec GTA VI.

Deux niveaux : `Check` pour les invariants (un échec casse la suite), `Known` pour les limites que mon analyse prédit (affiche OK ou LIMITE CONNUE sans casser la suite). Quand le code est corrigé, `Known` devient `Check`.

| Votre demande | Couverture |
| --- | --- |
| Flux compressés au-delà de 64 Mio | Cas lourd : flux incompressible de 70 Mio, entrée construite à la main pour isoler Rpf9EntryStreams de l'indexeur ; bombe de zéros de plus de 256 Mio |
| Pointeurs qui ressemblent à de vrais pointeurs | Donnée 0x50000050 suivie d'un mot nul (caractérisation de l'absorption à tort), mot haut non nul, offset 0x5FFFFFF0, faux pointeur dans un bloc de 64 Kio |
| Pages mal découpées | Faux positif qui réduit la page graphique : vérifie que Notes le détecte, puis que le découpage imposé le corrige |
| Archives tronquées ou modifiées après indexation | Taille de flux changée, mêmes tailles, troncature en plein flux, flux corrompu, archive supprimée, annulation |
| Plusieurs flux système et graphiques | Chaîne de 4 flux système et 3 graphiques, chaîne rompue, découpage imposé |
| Ressources sans page graphique | Un seul flux ; chaîne couvrant tout ; découpage imposé à N |
| Données invalides, tailles extrêmes | Liste vide, null, hors bornes, page de 15 octets, carte de pages hors page, TryRead avec longueur int.MaxValue, 400 ressources aléatoires à graine fixe, plafonds 256 Mio et 1 Gio |
| Coût de relecture | 1 500 flux dans une entrée : chronométrage, et arrêt anticipé quand l'index annonce moins de flux |

## 8. Vérification sur de vraies archives : ce qui reste impossible à confirmer

Aucun échantillon n'était disponible. **Je ne peux confirmer aucun des points suivants** :

- la lecture correcte des entrées d'une archive GTA VI ;
- le nombre réel de flux par ressource et la validité de l'hypothèse « un flux zlib = un flux RAGE » ;
- la séparation des pages et le taux de faux positifs de la règle de pointeurs ;
- la reconnaissance des ressources 3D (offset +0xA8 du nom interne, signature 0DRP, pointeur à +8) ;
- la reconstruction correcte de géométries.

**Comment obtenir ces réponses.** Le rapport de conformité du patch 5 sait déjà vérifier l'en-tête, la cohérence index et flux, et les pointeurs hors page sur le plus petit .rpf RPF9 du dossier. Lancez-le sur un échantillon que vous possédez, puis relevez : le nombre de flux par entrée, leurs tailles, le nombre de pointeurs retenus par Scan. Ces trois mesures valident ou invalident directement les sections 4.1 et 4.2.

## 9. Blocages restants et prochaines modifications vers l'affichage réel

**Blocages.**

1. Aucune donnée réelle : le découpage en pages est une hypothèse (4.1, 4.2).
2. Aucun décodeur de modèles GTA VI : le format des géométries, des index, des meshlets, des sous-meshes n'est dans aucun patch.
3. Le chemin vers MeshData et vers la visionneuse n'est ni câblé ni inspecté.
4. La compilation de GtaAll.Rage n'est pas confirmée (4.7).

**Étapes recommandées, dans cet ordre.**

1. Appliquer les patchs sur une branche, compiler, lancer la suite existante, puis le fichier de tests proposé. Corriger ce que 4.3 et 4.4 prédisent.
2. Lancer le rapport de conformité sur un vrai .rpf RPF9. Décider du découpage d'après les mesures, pas d'après la description tierce.
3. Lire GtaAll.Models, MeshData, ModelTests et la visionneuse ; lister ce qui est réutilisable avant d'écrire du code.
4. Écrire un décodeur de géométrie minimal pour **un** type (par exemple dr) : lecture de l'en-tête dans la page système, résolution des pointeurs avec RageResourcePages.TryRead, vertex et index depuis la page graphique. Sortie : MeshData via un adaptateur. Un modèle simple affiché vaut mieux que cinq décodeurs partiels.
5. Câbler l'explorateur : ResourceItem.Tag (Rpf9Entry) vers Read, Split, décodeur, adaptateur, visionneuse, en tâche d'arrière-plan avec annulation et affichage des Notes.
6. Textures et matériaux via les projets existants (GtaAll.Textures, GtaAll.Imaging), puis LOD, puis squelettes, skinning et animations.
7. Prise en charge de GTA V : le dépôt a déjà des tests RPF7 (intégrité, entrées anormales, fuzz) et une suite de modèles. À ma connaissance, les ressources GTA V partagent les espaces de pointeurs 0x5… et 0x6…, avec des tailles de pages codées dans l'en-tête. Si vous possédez GTA V, ses archives pourraient fournir **plus tôt** un banc d'essai réel pour RagePointer, RageResourcePages et l'adaptateur MeshData. À vous de décider si cet ordre vous convient mieux que GTA VI d'abord.

## 10. Limites de ce rapport

Tout ce qui précède vient de la lecture de cinq patchs. Je n'ai vu ni le reste du dépôt, ni ZlibInflater, ni la boucle complète de l'indexeur, ni MeshData. Les constats qui dépendent d'eux sont marqués « à vérifier ». Aucune compilation, aucun test, aucune archive réelle : tout statut « compilé », « testé » ou « vérifié sur fichier GTA » ci-dessus est donc soit « non vérifié ici », soit « annoncé par les patchs ».
