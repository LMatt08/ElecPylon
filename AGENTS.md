# AGENTS.md — Règles projet BaslerScopeViewer

## Identité du projet
Utilitaire desktop Windows ultra-léger de visualisation live pour microscope trinoculaire équipé d'une caméra industrielle Basler GigE (acA1600-20gm, a2A1920-51gmBAS, acA2440-20gm). Remplace uniquement l'interface pylon Viewer en conservant le pilote Basler GigE Vision Filter Driver.

## Stack technique figée (non négociable)
- Langage : C# (.NET 10), nullable activé : `net10.0` pur pour `BaslerScope.Core` et `tests/BaslerScope.Core.Tests`, `net10.0-windows` pour `BaslerScope.App` et `BaslerScope.Pylon`.
- UI : WPF (zéro framework MVVM lourd, zéro dépendance NuGet UI tierce).
- Plateforme : **x64 strict** (`PlatformTarget = x64`). Interdiction formelle d'utiliser `AnyCPU`.
- Caméra : SDK officiel Basler pylon référencé localement via propriété MSBuild (voir `.agents/rules/pylon-sdk.md`).

## Architecture obligatoire
Découpage strict en 3 projets :
- `src/BaslerScope.Core` : contrats (`ICameraSource`, `CameraCapabilities`, `FrameView`), `MockCameraSource`, traitement LUT (`FrameLutProcessor`). Zéro référence à WPF ni à Basler.
- `src/BaslerScope.Pylon` : implémentation `BaslerCameraSource`. Seul projet autorisé à référencer `Basler.Pylon`.
- `src/BaslerScope.App` : fenêtre WPF, affichage `WriteableBitmap`, raccourcis clavier, presse-papiers, export PNG.

## Invariants de performance et de fiabilité
1. **Stratégie anti-latence (`LatestImageOnly`)** : si le thread UI est occupé au moment où une nouvelle trame arrive, rejeter silencieusement la trame via synchronisation atomique (`Interlocked`), sans empiler de file d'attente.
2. **Zéro allocation par image** : réutiliser un seul `WriteableBitmap` (`Bgra32`) alloué à la résolution courante. Interdiction d'instancier un `Bitmap`, `BitmapSource` ou tableau `byte[]` dans la boucle de trame.
3. **Conversion Mono8 en une passe** : boucle `unsafe` appliquant une LUT précalculée de 256 entrées `uint` (`Bgra32`) combinant correction Gamma et alerte Zebra (pixels à 255 colorés en rouge vif si Zebra actif).
4. **Testabilité sans matériel** : l'application doit toujours pouvoir démarrer et être testée avec `MockCameraSource` (`--mock` ou fallback explicite).

## Règles de travail pour l'agent
- **Plan avant code** : pour chaque jalon ou tâche non triviale, proposer un plan court (fichiers touchés, responsabilités, risques) et attendre validation explicite avant d'écrire du code.
- **Un jalon à la fois** : ne jamais implémenter des fonctionnalités d'un jalon futur ni de la section "Hors périmètre" de `SPEC.md`.
- **Aucune dépendance non demandée** : ne jamais ajouter de paquet NuGet sans validation préalable.
- **Vérification obligatoire** : après chaque modification, exécuter `dotnet build -p:Platform=x64` et les tests unitaires de `BaslerScope.Core` (sans jamais tenter de connexion réseau ou caméra réelle en test).