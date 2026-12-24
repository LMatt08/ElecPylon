# ElecPylon (BaslerScopeViewer)

Viewer desktop Windows ultra-léger en C# / WPF (.NET 10, `x64` strict) pour caméra industrielle Basler GigE montée sur binoculaire d'établi Vevor.

Conçu pour un usage quotidien en électronique (inspection et soudure PCB) afin de remplacer l'interface lourde de `pylon Viewer` par un affichage instantané, tout en conservant le pilote réseau Basler GigE Vision Filter Driver.

## Matériel visé
- Actuel : Basler `acA1600-20gm` (1626×1236, Mono8, 20 fps, GigE PoE, SFNC 1.x)
- Cibles compatibles : `a2A1920-51gmBAS` (SFNC 2.x), `acA2440-20gm`
- Mode simulation intégré (`--mock`) pour travailler et tester sans caméra branchée

## Fonctionnalités
- **Pipeline temps réel zéro allocation** : triple buffer SPSC lock-free (`LatestImageOnly`), un unique `WriteableBitmap` (`Bgra32`) réutilisé, conversion `Mono8` en une passe `unsafe` par LUT 256 entrées.
- **Gamma logiciel (`0.3` à `2.0`)** : débouche le marquage des boîtiers IC noirs sans surexposer les brasures.
- **Zebra (`255`)** : surligne en rouge vif les pixels écrêtés sur l'étain brillant.
- **Orientation écran** : Flip H, Flip V et Rotation 90° horaire mémorisés dans `settings.json`.
- **Navigation** : Fit automatique, échelle 1:1 (100 %), zoom molette centré sous le curseur, déplacement au clic-glisser.
- **Capture d'établi** : gel d'image (`Freeze`), copie presse-papiers et export PNG horodaté générés avec Gamma et orientation appliqués, sans l'overlay Zebra.

## Raccourcis clavier

| Touche | Action |
| :--- | :--- |
| `Espace` | Freeze / Live |
| `Z` | Activer / désactiver le Zebra |
| `H` / `V` | Miroir horizontal / vertical (repère écran) |
| `R` | Rotation 90° horaire (repère écran) |
| `F` ou `0` | Ajuster à la fenêtre (Fit) |
| `1` | Zoom 100 % (1:1) |
| `Ctrl+C` | Copier l'image propre dans le presse-papiers (sans Zebra) |
| `S` | Enregistrer un PNG horodaté (`YYYYMMDD_HHMMSS.png`, sans Zebra) |

## Architecture
- `src/BaslerScope.Core` (`net10.0`) : contrats caméra, `MockCameraSource`, mailbox SPSC `LatestFrameMailbox`, `FrameLutProcessor`, orientation et persistance `settings.json`. Zéro dépendance WPF ou Basler.
- `src/BaslerScope.Pylon` (`net10.0-windows`) : intégration isolée du SDK officiel `Basler.Pylon` (aucun binaire propriétaire commité dans le dépôt).
- `src/BaslerScope.App` (`net10.0-windows`) : interface WPF minimaliste (barre d'outils escamotable, rendu `WriteableBitmap`, captures).
- `tests/BaslerScope.Core.Tests` (`net10.0`) : tests unitaires xUnit.

## Prérequis et compilation
- Windows 10/11 x64
- .NET 10 SDK (`x64`)
- Basler pylon Runtime / Development SDK installé localement (`PYLON_DEV_DIR`, résolu via `Directory.Build.props`, surchargeable dans `Directory.Build.props.local`)

Avec `make` :
```powershell
make build
make test
make run-mock CONFIG=Release
```

Ou directement avec `dotnet` :
```powershell
dotnet build BaslerScopeViewer.sln -c Release -p:Platform=x64
dotnet test BaslerScopeViewer.sln -c Release -p:Platform=x64
dotnet run --project src/BaslerScope.App/BaslerScope.App.csproj -c Release -p:Platform=x64 -- --mock
```

## État d'avancement
- [x] Jalon 1 — Socle `x64`, `BaslerScope.Core`, mire `MockCameraSource`, triple buffer SPSC et affichage WPF
- [x] Jalon 2 — Outils d'établi (LUT Gamma/Zebra, orientation, zoom/pan, Freeze, `Ctrl+C`, export PNG, `settings.json`)
- [x] Jalon 3 — Couche `BaslerScope.Pylon` (acquisition GigE SFNC 1.x/2.x, exposition + Auto Once, reconnexion auto)
- [ ] Jalon 4 — Validation sur banc réel (`acA1600-20gm`)
