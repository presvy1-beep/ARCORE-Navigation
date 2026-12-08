# ARNav

ARNav guides visitors along the second-floor corridors of the Ecole building with world-space AR arrows. It is a Unity Android project intended for ARCore-compatible phones.

## Scope and features

The supported entrances are ELT 3, ELT 4, ELT 5, ELT 6, ELT 7, ECR 17, and ECR 18. The user chooses a starting entrance and destination. A corridor graph and A* search produce a walkable route with turns and curves. Cyan floor arrows show the upcoming route, and the interface displays remaining walking distance and arrival status.

ARCore supplies visual-inertial camera tracking. The selected entrance establishes the initial map position; Hybrid MiniGPS maintains separate AR-derived and GPS estimates and filters unreliable indoor GPS. Heading alignment uses the available compass and corridor references. If direction remains uncertain, the app labels its facing-direction preview as approximate. Floor height can come from a reliable detected plane or a fixed estimate based on the phone's starting height.

## Technology and build

- Unity **6000.6.8f1** with AR Foundation, ARCore XR, and Universal Render Pipeline
- Android, ARM64, IL2CPP, portrait orientation
- An ARCore-compatible Android device with Google Play Services for AR and camera permission

Open this folder as a Unity project with the pinned editor version. Run `Unity.exe -batchmode -quit -projectPath <project-directory> -executeMethod ARNavBuild.BuildApk -logFile <log-file>` to generate `Builds/Android/ARNav.apk`. The build script regenerates the route graph from the retained Ecole source NavMesh and packages the AR scene. `Assets/Editor/ARNavAudit.cs` contains the automated corridor, route, and navigation checks.

Build outputs, Unity caches, local diagnostic exports, and private signing keys are excluded from Git. The project uses Unity's local signing configuration; configure a private release keystore outside the repository if a production signature is required.

## Use

1. Stand outside the selected classroom entrance. Face along the route's first corridor segment when tapping **Start**; this provides a fallback direction if sensor heading is unreliable.
2. Select **From** and **To**, then tap **Start**. Allow camera and location access when prompted. Location access is optional for core navigation.
3. Follow the cyan arrows and the remaining walking distance. **Stop** cancels navigation. A sustained, localized arrival displays **Destination Reached**.

Valid AR tracking and camera frames are required before arrows appear. A detected floor plane is optional. The hidden developer menu is opened with five taps in the upper-right corner and includes independent arrow diagnostics and a local MiniGPS log export.

## Limits

Indoor GPS and compass readings can be inaccurate. Approximate heading previews are labeled and cannot confirm arrival. Corridor alignment and arrow clearance depend on the retained floor-plan geometry and the user's correct choice of starting entrance. Automated tests and an APK build cannot replace a physical corridor check on the target phone.
