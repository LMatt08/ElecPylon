# SPEC.md — BaslerScopeViewer (V1 validée + Extensions V2)

## Objectif
Remplacer `pylon Viewer` au quotidien sur un établi d'électronique (inspection/soudure PCB sur binoculaire/trinoculaire Vevor) par un viewer natif instantané, calibré pour nos réglages réels.

## Matériel cible
- Actuel (validé sur banc) : Basler `acA1600-20gm` (1626×1236, Mono8, 20 fps, GigE PoE, SFNC 1.x).
- Évolutions prévues : `a2A1920-51gmBAS` (1920×1200, 51 fps, SFNC 2.x) et `acA2440-20gm` (2448×2048, ~23 fps).

## Périmètre fonctionnel V1 (Jalons 1 à 4 — Validés)
1. **Démarrage sans friction**
   - Connexion automatique à la première caméra Basler GigE détectée.
   - Reconnexion automatique toutes les 2 s si la caméra est débranchée/rebranchée (PoE / dongle USB-RJ45).
   - Mode simulation `--mock` (mire animée avec dégradé et zone saturée à 255 pour tester Exposition, Gamma et Zebra).
2. **Affichage et orientation**
   - Flux live occupant un maximum de surface, zoom Fit (`F`/`0`), 100 % (`1`), molette centrée sous le curseur et pan souris.
   - Flip Horizontal (`H`), Flip Vertical (`V`), Rotation 90° horaire (`R`) dans le repère écran.
3. **Réglages image essentiels (barre escamotable)**
   - Curseur **Exposition** (µs, échelle logarithmique plafonnée ergonomiquement à 500 ms) + bouton **Auto Once** (`A`).
   - Curseur **Gamma** logiciel via LUT (`0.3` à `2.0`, défaut `1.0`) pour déboucher les boîtiers noirs sans brûler l'étain.
   - Toggle **Zebra** (`Z`) : surligne en rouge vif les pixels écrêtés à `255`.
4. **Actions d'établi & Barre d'état**
   - **Freeze / Live** : barre `Espace` (gèle le slot courant sans copie, tout en permettant Gamma, Zebra, zoom et exports).
   - **Exports** : copie presse-papiers et capture PNG horodatée sans l'overlay Zebra.
   - **Barre d'état** : modèle caméra, résolution, FPS lissés sur 1 s, état connexion, compteurs séparés `UI skip` et `Err. réseau`, badge `FREEZE` et notifications discrètes.

## Extensions Établi V2 (Jalons 5 à 7)
1. **Persistance robuste et double export Brut / Annoté (Jalon 5)**
   - Persistance atomique dans `%LOCALAPPDATA%\ElecPylon\settings.json` (avec migration douce depuis un éventuel ancien `settings.json` local) et dossier de capture par défaut `Pictures\ElecPylon` vérifié en écriture + ouverture rapide dans l'Explorateur.
   - Modèle vectoriel en coordonnées capteur continues `[0..W] × [0..H]` (convention demi-pixel `(col + 0.5, row + 0.5)` au centre optique du pixel) avec bijection exacte `SensorToOriented` ↔ `OrientedToSensor` sur les 8 symétries du groupe diédral.
   - Calque vectoriel WPF à épaisseur de trait constante à l'écran quel que soit le zoom, validé dès le Jalon 5 par un **Réticule central commutable (`G`)**.
   - Double pipeline d'export (toujours avec Gamma + Orientation et sans Zebra) :
     - **Brut** : `S` (`YYYYMMDD_HHMMSS.png`) et `Ctrl+C`.
     - **Annoté** : `Ctrl+S` (`YYYYMMDD_HHMMSS_annot.png`) et `Ctrl+Shift+C` rastérisés à la résolution native (`96 DPI`).
2. **Métrologie calibrée (Jalon 6)**
   - Étalonnage 2D sur **mire quadrillée 100 µm × 100 µm** (calcul d'échelle `µm/px`, contrôle d'anisotropie/inclinaison et résidu de distorsion optique) et étalonnage multi-traits 1D sur réglette ou pas connu.
   - Profils d'optique / crans de zoom mémorisés et accrochage sub-pixel sur fronts.
   - Outils de mesure interactifs en repère capteur (distance point-à-point, pas de broches, diamètre via/pastille, angle) et édition/suppression d'annotations.
3. **Détection de boîtiers & aide à la sérigraphie (Jalon 7)**
   - Détection géométrique assistée de contours de boîtiers CMS/traversants et repérage/lecture de marquage boîtier et sérigraphie PCB projetés sur le calque d'annotations capteur.
   - Isolation architecturale stricte : si des bibliothèques externes de vision ou d'OCR (`x64`, exécution locale) sont requises, elles seront confinées dans un projet dédié `BaslerScope.Vision` afin que `BaslerScope.Core` demeure sans aucune dépendance externe.

## Explicitement HORS PÉRIMÈTRE
- Enregistrement vidéo (AVI/MP4).
- Gestion multi-caméra simultanée.
- Arborescence générique des paramètres GenICam.
- Traitement couleur / débayerisation (capteurs monochromes uniquement).
- Systèmes de plugins, mises à jour automatiques, cloud ou télémétrie.

## Jalons séquentiels (validation + commit entre chaque jalon)
- [x] **Jalon 1 — Socle + Mire** : solution x64, `BaslerScope.Core` (`ICameraSource`, `MockCameraSource`, `LatestFrameMailbox`, tests unitaires), fenêtre WPF `WriteableBitmap` zéro allocation.
- [x] **Jalon 2 — Outils d'établi** : `FrameLutProcessor` (Gamma + Zebra en `unsafe`), Flip H/V, Rotation 90°, Zoom/Pan, Freeze (`Espace`), `Ctrl+C`, sauvegarde PNG (`S`).
- [x] **Jalon 3 — Couche Basler** : `BaslerScope.Pylon` (`BaslerCameraSource`, abstraction SFNC 1.x/2.x, exposition log + Auto Once, reconnexion auto 2 s, gestion trames GigE incomplètes).
- [x] **Jalon 4 — Validation banc réel** : validation sur Basler `acA1600-20gm` (20 fps, exposition, Auto Once, reconnexion PoE, 0 deadlock).
- [ ] **Jalon 5 — Persistance `%LOCALAPPDATA%`, dossier de capture vérifié, réticule & double export Brut / Annoté**.
- [ ] **Jalon 6 — Métrologie calibrée (mire 2D 100 µm × 100 µm, réglette 1D, profils optiques, mesures sub-pixel)**.
- [ ] **Jalon 7 — Détection boîtiers & sérigraphie (`BaslerScope.Vision` isolé si dépendances vision/OCR x64)**.
