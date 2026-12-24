# SPEC.md — BaslerScopeViewer (V1)

## Objectif
Remplacer `pylon Viewer` au quotidien sur un établi d'électronique (inspection/soudure PCB sur microscope trinoculaire Vevor) par un viewer natif instantané, calibré pour nos réglages réels.

## Matériel cible
- Actuel : Basler `acA1600-20gm` (1626x1236, Mono8, 20 fps, GigE PoE, SFNC 1.x).
- Évolutions prévues : `a2A1920-51gmBAS` (1920x1200, 51 fps, SFNC 2.x) et `acA2440-20gm` (2448x2048, ~23 fps).

## Périmètre fonctionnel V1
1. **Démarrage sans friction**
   - Connexion automatique à la première caméra Basler GigE détectée.
   - Reconnexion automatique si la caméra est débranchée/rebranchée.
   - Mode simulation `--mock` (mire animée avec dégradé et zone saturée à 255 pour tester Gamma et Zebra).
2. **Affichage et orientation**
   - Flux live occupant un maximum de surface, zoom fit / 100 % / molette centrée.
   - Flip Horizontal (`H`), Flip Vertical (`V`), Rotation 90° (`R`) avec mémorisation dans un fichier JSON local (`settings.json`).
3. **Réglages image essentiels (barre latérale compacte ou barre basse escamotable)**
   - Curseur **Exposition** (µs, échelle logarithmique pour rester précis à faible expo) + bouton **Auto Once** (`A`).
   - Curseur **Gamma** logiciel via LUT (`0.3` à `2.0`, défaut `1.0`) pour déboucher les boîtiers noirs sans brûler l'étain.
   - Toggle **Zebra** (`Z`) : surligne en rouge vif les pixels écrêtés à `255`.
4. **Actions d'établi**
   - **Freeze / Live** : barre `Espace` (gèle l'affichage tout en permettant encore le zoom, le `Ctrl+C` et la sauvegarde).
   - **Copie presse-papiers** : `Ctrl+C` copie l'image courante (orientation + Gamma appliqués, optionnellement sans le Zebra) au format bitmap.
   - **Capture PNG** : `S` enregistre un PNG horodaté (`YYYYMMDD_HHMMSS.png`) dans le dossier configuré, avec notification discrète dans la barre d'état.
5. **Barre d'état minimale**
   - Modèle caméra, résolution, FPS réels, état connexion, indicateur FREEZE.

## Explicitement HORS PÉRIMÈTRE V1 (ne pas implémenter)
- Enregistrement vidéo (AVI/MP4).
- Gestion multi-caméra simultanée.
- Arborescence générique des paramètres GenICam.
- Réticule et outil de mesure calibré en µm (réservé à la V2).
- Traitement couleur / débayerisation (capteurs monochromes uniquement en V1).
- Systèmes de plugins, mises à jour automatiques, télémétrie.

## Jalons séquentiels (validation + commit entre chaque jalon)
- **Jalon 1 — Socle + Mire** : solution x64, `BaslerScope.Core` (`ICameraSource`, `MockCameraSource`, tests unitaires), fenêtre WPF affichant le flux dans un `WriteableBitmap` sans fuite mémoire.
- **Jalon 2 — Outils d'établi** : `FrameLutProcessor` (Gamma + Zebra en `unsafe`), Flip H/V, Rotation 90°, Freeze (`Espace`), `Ctrl+C`, sauvegarde PNG (`S`), persistance `settings.json`.
- **Jalon 3 — Couche Basler** : `BaslerScope.Pylon` (`BaslerCameraSource`, abstraction SFNC 1.x/2.x, reconnexion auto, gestion propre de la fermeture).
- **Jalon 4 — Validation banc réel** : tests sur la `acA1600-20gm`, vérification 0 deadlock au débranchement PoE, ajustements ergonomiques.