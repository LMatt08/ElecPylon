---
trigger: glob
globs: "src/BaslerScope.Pylon/**/*.cs, **/*.csproj, Directory.Build.props*"
description: Contraintes strictes d'intégration du SDK Basler pylon .NET en x64
---

# Règles d'intégration Basler pylon

1. **Interdiction de commiter les binaires Basler** : ne jamais copier `Basler.Pylon.dll` ni aucune DLL native pylon dans le dépôt.
2. **Interdiction des paquets NuGet non officiels** : ne jamais référencer de wrapper communautaire ni de vieux paquet NuGet incompatible avec le runtime installé.
3. **Résolution par propriété MSBuild** : référencer `Basler.Pylon.dll` via `$(PylonDevDir)` définie dans `Directory.Build.props` avec surcharge possible dans `Directory.Build.props.local` (ignoré par Git). La propriété lit la variable d'environnement `PYLON_DEV_DIR` (valeur par défaut Windows : `C:\Program Files\Basler\pylon\Development\`), la normalise avec `[MSBuild]::EnsureTrailingSlash('$(PylonDevDir)')` et expose `$(PylonDotNetAssembly)` pointant vers `$(PylonDevDir)Assemblies\Basler.Pylon\net8.0\x64\Basler.Pylon.dll`.
4. **Compatibilité SFNC 1.x et 2.x obligatoire** : ne jamais coder en dur un seul nom de nœud GenICam. À l'ouverture de la caméra, sonder dynamiquement `Parameters.Contains(...)` pour :
   - Exposition : `ExposureTime` (SFNC 2.x / a2A) ou `ExposureTimeAbs` (SFNC 1.x / acA).
   - Gain : `Gain` (SFNC 2.x) ou `GainRaw` (SFNC 1.x).
   - Auto-exposition : `ExposureAuto` (`Once` / `Off`).
   - PixelFormat : forcer `Mono8` à l'initialisation si disponible.
5. **Anti-deadlock strict sur le cycle de vie** :
   - Ne jamais appeler `Dispatcher.Invoke` (synchrone) depuis le callback `StreamGrabber.ImageGrabbed` ni depuis `Camera.ConnectionLost`. Toujours utiliser `BeginInvoke` asynchrone ou signalisation non bloquante.
   - À la fermeture de la fenêtre ou sur `ConnectionLost`, arrêter le grab, désabonner les événements et appeler `Close()` + `Dispose()` hors du callback pour éviter tout verrouillage croisé avec le thread UI.
6. **Reconnexion propre** : en cas de perte de connexion (coupure PoE ou dongle débranché), passer l'état à `Disconnected` sans crasher l'application et relancer un scan léger périodique (toutes les 2 s).