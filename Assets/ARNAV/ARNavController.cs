using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Android;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;

namespace ARNav
{
    public sealed class ARNavController : MonoBehaviour
    {
        public RouteGraph graph;
        public Camera arCamera;
        public ARPlaneManager planeManager;
        public ARRaycastManager raycastManager;
        public ARCameraManager cameraManager;
        public GameObject arrowPrefab;
        [Range(.8f, 1.2f)] public float arrowSpacing = 1f;
        [Range(.03f, .05f)] public float arrowFloorOffset = .04f;
        [Range(.8f, 2f)] public float assumedPhoneHeight = 1.4f;
        [Range(.05f, .3f)] public float wallClearance = .1f;
        [Range(5, 16)] public int maxVisibleArrows = 10;
        public float arrivalRadius = 1f;
        public float offRouteThreshold = 1.8f;
        [Range(1f, 5f)] public float offRouteDwellSeconds = 2f;

        readonly FloorEstimator floor = new FloorEstimator();
        readonly AutomaticAlignment alignment = new AutomaticAlignment();
        readonly MiniGpsService miniGps = new MiniGpsService();
        readonly List<string> diagnosticRows = new List<string>(1800);
        readonly List<GameObject> pool = new List<GameObject>();
        readonly List<Vector3> routeMap = new List<Vector3>();
        readonly List<Vector3> routeWorld = new List<Vector3>();
        readonly List<float> cumulative = new List<float>();
        readonly List<Vector3> diagnosticPoints = new List<Vector3>();
        Transform mapRoot;
        GameObject arrivalMarker;
        LineRenderer geometryLine;
        GUIStyle panelStyle, buttonStyle, labelStyle, titleStyle;
        Texture2D panelTexture, buttonTexture;
        int fromRoom, toRoom = 1, openDropdown = -1, developerTaps;
        int cameraFrames, activeArrows, activeSegment, wallConflictFrames;
        float lastCameraFrame, startTime, progress, offRouteTimer, arrivalTimer, logTimer, clearanceLogTime, crossTrack, initialHeading;
        float diagnosticTimer;
        Vector3 startCameraPosition;
        Vector3 startForward, startMapDirection;
        Vector3 lastProgressCamera;
        bool pendingStart, poseCaptured, previewPlaced, navigating, diagnostic, arrived, developerMenu, wallPaused, offRoute;
        bool approximateAlignment, diagnosticsOverlay, gpsStarted;
        string status = "Starting ARCore";
        string arrowRejectReason = "none", diagnosticExportPath = "not exported";
        ARSessionState lastSessionState;
        double directGpsMetres;

        public bool CameraReady => cameraFrames >= 3 && Time.realtimeSinceStartup - lastCameraFrame < 2.5f;
        public bool TrackingReady => ARSession.state == ARSessionState.SessionTracking && CameraReady && ActiveLoaderName != "none";
        public bool FloorReady => floor.Ready;
        public bool IsNavigating => navigating;
        public bool AlignmentReady => alignment.Ready;
        public int ActiveArrowCount => activeArrows;
        public float RemainingWalkingMetres => cumulative.Count > 0 ? Mathf.Max(0, cumulative[cumulative.Count - 1] - progress) : 0;
        public static bool CanEstablishRoute(bool tracking, bool capturedPose, bool headingReady)
            => tracking && capturedPose && headingReady;
        public string ActiveLoaderName => XRGeneralSettings.Instance && XRGeneralSettings.Instance.Manager && XRGeneralSettings.Instance.Manager.activeLoader
            ? XRGeneralSettings.Instance.Manager.activeLoader.GetType().Name : "none";

        void Awake()
        {
            mapRoot = new GameObject("Stable Ecole map frame").transform;
            if (!arCamera) arCamera = Camera.main;
            if (!planeManager) planeManager = FindAnyObjectByType<ARPlaneManager>();
            if (!raycastManager) raycastManager = FindAnyObjectByType<ARRaycastManager>();
            if (!cameraManager && arCamera) cameraManager = arCamera.GetComponent<ARCameraManager>();
            if (cameraManager) cameraManager.frameReceived += OnCameraFrame;
            Input.compass.enabled = true;
            Input.gyro.enabled = true;
            if (arrowPrefab)
            {
                for (int i = 0; i < maxVisibleArrows; i++)
                {
                    var arrow = Instantiate(arrowPrefab);
                    arrow.name = "World arrow " + i;
                    arrow.SetActive(false);
                    pool.Add(arrow);
                }
                arrivalMarker = Instantiate(arrowPrefab);
                arrivalMarker.name = "Destination Reached indicator";
                arrivalMarker.transform.localScale = Vector3.one * 1.5f;
                arrivalMarker.SetActive(false);
            }
            diagnosticRows.Add("utc,tracking,gpsAvailable,gpsTimestamp,rawLat,rawLon,arLat,arLon,fusedLat,fusedLon,mapLat,mapLon,gpsAccuracy,altitude,verticalAccuracy,arX,arY,arZ,initialHeading,currentHeading,alignmentConfidence,approximate,segment,crossTrack,travelled,remainingWalking,directGeographic,arrows,arrowReason");
            Debug.Log($"ARNav boot graphics={SystemInfo.graphicsDeviceType} pipeline={GraphicsSettings.currentRenderPipeline?.name} camera={arCamera?.name} loader={ActiveLoaderName}");
        }

        IEnumerator Start()
        {
            if (Application.platform == RuntimePlatform.Android && !Permission.HasUserAuthorizedPermission(Permission.Camera))
            {
                Debug.Log("ARNav camera permission requested");
                Permission.RequestUserPermission(Permission.Camera);
                while (!Permission.HasUserAuthorizedPermission(Permission.Camera))
                { status = "Allow camera access"; yield return new WaitForSeconds(.5f); }
            }
            Debug.Log("ARNav camera permission granted");
            if (Application.platform == RuntimePlatform.Android && !Permission.HasUserAuthorizedPermission(Permission.FineLocation))
                Permission.RequestUserPermission(Permission.FineLocation);
            TryStartLocation();
        }

        void OnDestroy()
        {
            if (cameraManager) cameraManager.frameReceived -= OnCameraFrame;
            if (panelTexture) Destroy(panelTexture);
            if (buttonTexture) Destroy(buttonTexture);
        }

        void OnCameraFrame(ARCameraFrameEventArgs args)
        {
            cameraFrames++;
            lastCameraFrame = Time.realtimeSinceStartup;
            if (cameraFrames == 1) Debug.Log("ARNav first live AR camera frame received");
        }

        void Update()
        {
            TryStartLocation();
            if (ARSession.state != lastSessionState)
            { lastSessionState = ARSession.state; Debug.Log($"ARNav session={lastSessionState} loader={ActiveLoaderName} frames={cameraFrames}"); }
            if (TrackingReady) floor.Update(arCamera, planeManager, raycastManager);
            UpdateMiniGps();
            RecordDiagnostic();
            if (!TrackingReady)
            {
                status = ARSession.state == ARSessionState.SessionTracking ? "Waiting for live camera" : "Scan surroundings";
                if (navigating && activeArrows > 0) Debug.LogWarning("ARNav navigation paused: tracking or camera frames lost");
                HideArrows("tracking or camera frames unavailable");
                return;
            }
            if (pendingStart)
            {
                if (!poseCaptured) CaptureStartPose();
                bool trueNorthAvailable = Input.location.status == LocationServiceStatus.Running &&
                    Input.location.lastData.horizontalAccuracy > 0 && Input.location.lastData.horizontalAccuracy < 30f;
                float heading = trueNorthAvailable ? Input.compass.trueHeading : Input.compass.magneticHeading;
                float accuracy = Input.compass.headingAccuracy;
                bool headingReady = alignment.Update(arCamera.transform, planeManager, heading, accuracy);
                bool facingAgrees = headingReady && AutomaticAlignment.AgreesWithFacing(
                    startMapDirection, alignment.YawDegrees, startForward);
                if (CanEstablishRoute(TrackingReady, poseCaptured, facingAgrees)) EstablishRoute(alignment.YawDegrees, false);
                else if (Time.unscaledTime - startTime >= 3f)
                {
                    float fallbackYaw = Vector3.SignedAngle(startMapDirection, startForward, Vector3.up);
                    EstablishRoute(fallbackYaw, true);
                }
                else
                {
                    status = headingReady ? "Heading uncertain" : "Finding direction";
                    if (Time.unscaledTime - startTime >= 2f) RenderApproximatePreview();
                }
            }
            if (approximateAlignment && navigating && !diagnostic &&
                (!alignment.Ready || AutomaticAlignment.AgreesWithFacing(startMapDirection,
                    alignment.YawDegrees, startForward)))
            {
                bool trueNorth = Input.location.status == LocationServiceStatus.Running &&
                    Input.location.lastData.horizontalAccuracy > 0 && Input.location.lastData.horizontalAccuracy < 30f;
                if (alignment.Update(arCamera.transform, planeManager,
                    trueNorth ? Input.compass.trueHeading : Input.compass.magneticHeading,
                    Input.compass.headingAccuracy) &&
                    AutomaticAlignment.AgreesWithFacing(startMapDirection, alignment.YawDegrees, startForward) &&
                    Vector3.Distance(Ground(arCamera.transform.position), Ground(startCameraPosition)) < 3f)
                    EstablishRoute(alignment.YawDegrees, false);
            }
            if (!navigating || routeWorld.Count < 2)
            {
                if (!pendingStart && !arrived && !diagnostic) status = "Face route, then Start";
                LogTelemetry(); return;
            }
            Vector3 ground = Ground(arCamera.transform.position);
            float trackedStep = Vector3.Distance(ground, Ground(lastProgressCamera));
            lastProgressCamera = arCamera.transform.position;
            if (trackedStep < 3f)
            {
                Vector3 matchPosition = diagnostic ? ground : Ground(mapRoot.InverseTransformPoint(arCamera.transform.position));
                int segment;
                float nearest = diagnostic
                    ? RouteProgress.Match(routeWorld, cumulative, matchPosition, progress, activeSegment, out crossTrack, out segment)
                    : NearestProgress(matchPosition, out crossTrack, out segment);
                progress = nearest; // Small forward and reverse ARCore steps accumulate every frame.
                activeSegment = segment;
                if (!diagnostic)
                {
                    PointAt(progress, out Vector3 matchedWorld, out _);
                    miniGps.SetMapMatched(mapRoot.InverseTransformPoint(matchedWorld), routeMap[0]);
                }
            }
            else Debug.LogWarning($"ARNav ignored AR tracking jump of {trackedStep:F1} m");
            float uncertainty = approximateAlignment ? 1.5f : Mathf.Clamp((1f - alignment.Confidence) * 2f, 0f, 1.5f);
            float toleratedCrossTrack = offRouteThreshold + uncertainty;
            offRouteTimer = RouteProgress.DeviationSeconds(offRouteTimer, crossTrack, toleratedCrossTrack, Time.deltaTime);
            offRoute = offRouteTimer >= offRouteDwellSeconds;
            wallPaused = PhysicalWallConflict(ground);
            if (wallPaused) { status = "Mapped wall conflict - check alignment"; HideArrows("persistent physical wall contradiction"); LogTelemetry(); return; }
            if (offRoute && crossTrack > toleratedCrossTrack + 2f)
            { status = "Position uncertain - return to corridor"; HideArrows("sustained large cross-track error"); LogTelemetry(); return; }
            float destinationDistance = Vector3.Distance(ground, Ground(routeWorld[routeWorld.Count - 1]));
            if (!diagnostic && !approximateAlignment && !offRoute && RemainingWalkingMetres <= arrivalRadius && crossTrack < .8f && destinationDistance <= arrivalRadius)
            {
                arrivalTimer += Time.deltaTime;
                if (RouteProgress.ShouldArrive(RemainingWalkingMetres, crossTrack, destinationDistance, arrivalTimer, arrivalRadius)) Arrive();
            }
            else arrivalTimer = 0;
            if (navigating)
            {
                status = offRoute ? "Position uncertain" :
                    approximateAlignment ? "Approximate direction" : "";
                RenderArrows();
            }
            LogTelemetry();
        }

        void TryStartLocation()
        {
            if (gpsStarted || Application.platform != RuntimePlatform.Android || !Input.location.isEnabledByUser ||
                !Permission.HasUserAuthorizedPermission(Permission.FineLocation)) return;
            Input.location.Start(5f, 1f);
            gpsStarted = true;
            Debug.Log("ARNav MiniGPS location service started; navigation does not depend on GPS");
        }

        void UpdateMiniGps()
        {
            if (TrackingReady && miniGps.HasStart) miniGps.UpdateAr(arCamera.transform.position);
            if (Input.location.status == LocationServiceStatus.Running)
            {
                var gps = Input.location.lastData;
                miniGps.IngestGps(new GpsReading
                {
                    latitude = gps.latitude, longitude = gps.longitude, altitude = gps.altitude,
                    horizontalAccuracy = gps.horizontalAccuracy, verticalAccuracy = gps.verticalAccuracy,
                    timestamp = gps.timestamp
                }, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d);
            }
            if (graph && graph.rooms != null && miniGps.HasStart)
            {
                var target = graph.rooms[toRoom];
                directGpsMetres = RouteGraph.HaversineMetres(miniGps.Fused.latitude, miniGps.Fused.longitude,
                    target.latitude, target.longitude);
            }
        }

        public void StartRoute()
        {
            if (!graph || fromRoom == toRoom) { status = "Select a different destination"; return; }
            if (!graph.TryPath(graph.rooms[fromRoom].node, graph.rooms[toRoom].node, out var path) || path.Count < 2)
            { status = "No corridor route"; return; }
            StopRoute();
            foreach (int node in path) routeMap.Add(graph.nodes[node].position);
            pendingStart = true; startTime = Time.unscaledTime; arrived = false;
            if (TrackingReady) CaptureStartPose();
            status = "Finding direction";
            Debug.Log($"ARNav Start from={graph.rooms[fromRoom].name} to={graph.rooms[toRoom].name} nodes={path.Count}");
        }

        void CaptureStartPose()
        {
            startCameraPosition = arCamera.transform.position;
            startForward = Ground(arCamera.transform.forward).normalized;
            if (startForward.sqrMagnitude < .5f) startForward = Ground(arCamera.transform.up).normalized;
            if (startForward.sqrMagnitude < .5f) startForward = Vector3.forward;
            floor.BeginAtCamera(startCameraPosition.y, assumedPhoneHeight);
            startMapDirection = routeMap[1] - routeMap[0];
            if (startMapDirection.magnitude < 2f && routeMap.Count > 2) startMapDirection = routeMap[2] - routeMap[1];
            startMapDirection = Ground(startMapDirection).normalized;
            alignment.Begin(graph, startCameraPosition, startMapDirection);
            initialHeading = Input.compass.magneticHeading;
            float initialYaw = Vector3.SignedAngle(startMapDirection, startForward, Vector3.up);
            miniGps.Begin(graph.rooms[fromRoom], startCameraPosition, initialYaw, AutomaticAlignment.AuthoredMapNorth(graph));
            startTime = Time.unscaledTime;
            poseCaptured = true;
            Debug.Log($"ARNav start pose={startCameraPosition} floorY={floor.Height:F2} provisional={floor.IsProvisional}");
        }

        void RenderApproximatePreview()
        {
            if (previewPlaced || pool.Count == 0) return;
            var arrow = pool[0];
            Vector3 position = startCameraPosition + startForward * 1.5f;
            position.y = floor.Height + arrowFloorOffset;
            arrow.transform.SetPositionAndRotation(position, Quaternion.LookRotation(startForward));
            arrow.transform.localScale = Vector3.one;
            arrow.SetActive(true);
            activeArrows = 1;
            previewPlaced = true;
        }

        void EstablishRoute(float yawDegrees, bool approximate)
        {
            pendingStart = false;
            approximateAlignment = approximate;
            mapRoot.rotation = Quaternion.AngleAxis(yawDegrees, Vector3.up);
            Vector3 startFloor = startCameraPosition; startFloor.y = floor.Height;
            mapRoot.position = startFloor - mapRoot.rotation * routeMap[0];
            miniGps.SetYaw(yawDegrees);
            routeWorld.Clear(); foreach (var point in routeMap) routeWorld.Add(mapRoot.TransformPoint(point));
            BuildLengths();
            activeSegment = 1;
            progress = NearestProgress(Ground(mapRoot.InverseTransformPoint(arCamera.transform.position)), out crossTrack, out activeSegment);
            lastProgressCamera = arCamera.transform.position;
            navigating = true; diagnostic = false;
            status = approximate ? "Approximate direction" : "";
            Debug.Log($"ARNav aligned yaw={yawDegrees:F1} approximate={approximate} confidence={alignment.Confidence:F2} source={alignment.Source} translation={mapRoot.position} routeMetres={cumulative[cumulative.Count - 1]:F1}");
            RenderArrows();
        }

        public void StopRoute()
        {
            pendingStart = poseCaptured = previewPlaced = navigating = diagnostic = arrived = offRoute = wallPaused = approximateAlignment = false;
            progress = arrivalTimer = offRouteTimer = 0; wallConflictFrames = 0;
            routeMap.Clear(); routeWorld.Clear(); cumulative.Clear(); diagnosticPoints.Clear();
            HideArrows();
            if (arrivalMarker) arrivalMarker.SetActive(false);
            if (geometryLine) geometryLine.enabled = false;
            status = "";
        }

        void Arrive()
        {
            navigating = false; arrived = true; HideArrows();
            if (arrivalMarker)
            {
                Vector3 at = routeWorld[routeWorld.Count - 1]; at.y = floor.Height + arrowFloorOffset;
                Vector3 direction = routeWorld[routeWorld.Count - 1] - routeWorld[routeWorld.Count - 2]; direction.y = 0;
                arrivalMarker.transform.SetPositionAndRotation(at, Quaternion.LookRotation(direction.normalized));
                arrivalMarker.SetActive(true);
            }
            status = "Destination Reached - " + graph.rooms[toRoom].name;
            Debug.Log("ARNav arrival=" + graph.rooms[toRoom].name);
        }

        void BuildLengths()
        {
            cumulative.Clear(); cumulative.Add(0);
            for (int i = 1; i < routeWorld.Count; i++) cumulative.Add(cumulative[i - 1] + Vector3.Distance(routeWorld[i], routeWorld[i - 1]));
        }

        static Vector3 Ground(Vector3 p) { p.y = 0; return p; }

        float NearestProgress(Vector3 localMap, out float distance, out int segment)
            => RouteProgress.Match(routeMap, cumulative, localMap, progress, activeSegment, out distance, out segment);

        bool PhysicalWallConflict(Vector3 ground)
        {
            if (!planeManager) return false;
            bool conflict = false;
            foreach (var plane in planeManager.trackables)
            {
                if (plane.alignment != PlaneAlignment.Vertical || plane.trackingState != TrackingState.Tracking || plane.size.x < 1.2f) continue;
                Vector3 normal = Vector3.ProjectOnPlane(plane.transform.up, Vector3.up).normalized;
                if (normal.sqrMagnitude < .5f) continue;
                for (float d = progress + .7f; d < Mathf.Min(progress + 5f, cumulative[cumulative.Count - 1]); d += 1f)
                {
                    PointAt(d, out Vector3 p, out _);
                    if (Mathf.Abs(Vector3.Dot(p - plane.transform.position, normal)) < .17f &&
                        Vector3.Distance(Ground(p), Ground(plane.transform.position)) < plane.size.x * .6f + .3f)
                    { conflict = true; break; }
                }
                if (conflict) break;
            }
            wallConflictFrames = conflict ? wallConflictFrames + 1 : Mathf.Max(0, wallConflictFrames - 2);
            if (wallConflictFrames == 12) Debug.LogWarning("ARNav mapped route conflicts with a persistent vertical plane");
            return wallConflictFrames >= 12;
        }

        void PointAt(float distance, out Vector3 point, out Vector3 direction)
        {
            int segment = 1;
            while (segment < cumulative.Count - 1 && cumulative[segment] <= distance + .001f) segment++;
            float length = cumulative[segment] - cumulative[segment - 1];
            float t = length > .001f ? (distance - cumulative[segment - 1]) / length : 0;
            point = Vector3.Lerp(routeWorld[segment - 1], routeWorld[segment], t);
            direction = Ground(routeWorld[segment] - routeWorld[segment - 1]).normalized;
        }

        void RenderArrows()
        {
            if (!arrowPrefab) { HideArrows("arrow prefab missing"); return; }
            if (!TrackingReady) { HideArrows("AR tracking or frames unavailable"); return; }
            if (!floor.Ready) { HideArrows("floor estimate unavailable"); return; }
            int used = 0, skipped = 0; float total = cumulative[cumulative.Count - 1];
            float first = Mathf.Ceil((progress + .45f) / arrowSpacing) * arrowSpacing;
            for (float d = first; d < Mathf.Min(total - .15f, progress + 8f) && used < pool.Count; d += arrowSpacing)
            {
                PointAt(d, out Vector3 point, out Vector3 forward);
                if (forward.sqrMagnitude < .5f) { skipped++; SetArrowReason("zero route tangent"); continue; }
                float scale = 1f;
                if (!diagnostic)
                {
                    Vector3 mapPoint = mapRoot.InverseTransformPoint(point);
                    Vector3 mapForward = Quaternion.Inverse(mapRoot.rotation) * forward;
                    if (!graph.ContainsArrowFootprint(mapPoint, mapForward, .29f, .43f, wallClearance))
                    {
                        scale = .7f;
                        if (!graph.ContainsArrowFootprint(mapPoint, mapForward, .29f * scale, .43f * scale, wallClearance))
                        { skipped++; SetArrowReason($"walkable footprint fails at route {d:F1} m"); continue; }
                    }
                }
                point.y = floor.Height + arrowFloorOffset;
                var arrow = pool[used++];
                arrow.transform.SetPositionAndRotation(point, Quaternion.LookRotation(forward));
                arrow.transform.localScale = Vector3.one * scale;
                if (!arrow.activeSelf) arrow.SetActive(true);
            }
            activeArrows = used;
            if (used == 0) SetArrowReason(skipped > 0 ? "all nearby footprints rejected" : "no upcoming route points");
            else if (skipped == 0) SetArrowReason("none");
            for (int i = used; i < pool.Count; i++) if (pool[i].activeSelf) pool[i].SetActive(false);
            if (skipped > 0 && Time.unscaledTime - clearanceLogTime > 5f)
            { clearanceLogTime = Time.unscaledTime; Debug.LogWarning($"ARNav clearance skipped={skipped} upcoming arrows"); }
        }

        void SetArrowReason(string reason)
        {
            if (arrowRejectReason == reason) return;
            arrowRejectReason = reason;
            Debug.Log("ARNav arrows: " + reason);
        }

        void HideArrows(string reason = "navigation stopped")
        {
            SetArrowReason(reason);
            activeArrows = 0;
            previewPlaced = false;
            foreach (var arrow in pool) if (arrow && arrow.activeSelf) arrow.SetActive(false);
        }

        public void RunDiagnostic(int mode)
        {
            if (!TrackingReady) { status = "Wait for AR tracking"; return; }
            floor.BeginAtCamera(arCamera.transform.position.y, assumedPhoneHeight);
            if (mode == 4) { ShowHeading(); return; }
            if (mode == 5) { ShowGeometry(); return; }
            StopRoute();
            Vector3 forward = Ground(arCamera.transform.forward).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            Vector3 origin = arCamera.transform.position + forward * 1.4f; origin.y = floor.Height;
            routeWorld.Add(origin);
            switch (mode)
            {
                case 0: routeWorld.Add(origin + forward * 1.6f); break;
                case 1: routeWorld.Add(origin + forward * 6f); break;
                case 2: routeWorld.Add(origin + forward * 3f); routeWorld.Add(origin + forward * 3f + right * 3f); break;
                case 3:
                    routeWorld.Add(origin + forward * 1.5f);
                    routeWorld.Add(origin + forward * 3f + right * .4f);
                    routeWorld.Add(origin + forward * 4.5f + right * 1.3f);
                    routeWorld.Add(origin + forward * 5.5f + right * 2.5f); break;
            }
            BuildLengths(); progress = 0; navigating = diagnostic = true;
            status = "Diagnostic route fixed in AR world";
            RenderArrows();
        }

        void ShowGeometry()
        {
            if (!alignment.Ready) { status = "Start a route to align geometry"; return; }
            if (!geometryLine)
            {
                var obj = new GameObject("Developer corridor geometry");
                geometryLine = obj.AddComponent<LineRenderer>();
                geometryLine.material = arrowPrefab.GetComponent<Renderer>().sharedMaterial;
                geometryLine.startWidth = geometryLine.endWidth = .025f;
                geometryLine.useWorldSpace = true;
            }
            geometryLine.positionCount = routeWorld.Count;
            for (int i = 0; i < routeWorld.Count; i++) geometryLine.SetPosition(i, routeWorld[i] + Vector3.up * .08f);
            geometryLine.enabled = true;
        }

        void ShowHeading()
        {
            if (!geometryLine)
            {
                var obj = new GameObject("Developer heading line");
                geometryLine = obj.AddComponent<LineRenderer>();
                geometryLine.material = arrowPrefab.GetComponent<Renderer>().sharedMaterial;
                geometryLine.startWidth = geometryLine.endWidth = .035f;
                geometryLine.useWorldSpace = true;
            }
            Vector3 north = AutomaticAlignment.NorthWorldFromDeviceTop(arCamera.transform.up, Input.compass.magneticHeading);
            Vector3 start = arCamera.transform.position; start.y = floor.Height + .07f;
            geometryLine.positionCount = 2;
            geometryLine.SetPosition(0, start);
            geometryLine.SetPosition(1, start + north * 2f);
            geometryLine.enabled = true;
            status = $"Magnetic north line; accuracy {Input.compass.headingAccuracy:F0} deg, confidence {alignment.Confidence:F2}";
        }

        void LogTelemetry()
        {
            if (Time.unscaledTime - logTimer < 2f) return;
            logTimer = Time.unscaledTime;
            string firstArrow = activeArrows > 0 ? $"{pool[0].transform.position}/{pool[0].transform.rotation.eulerAngles}" : "none";
            Debug.Log($"ARNav telemetry session={ARSession.state} loader={ActiveLoaderName} frames={cameraFrames} floor={floor.Ready} provisional={floor.IsProvisional} y={floor.Height:F2} horizontal={floor.HorizontalCount} vertical={floor.VerticalCount} compass={Input.compass.magneticHeading:F1} accuracy={Input.compass.headingAccuracy:F1} alignment={alignment.Confidence:F2} approximate={approximateAlignment} source={alignment.Source} map={mapRoot.position}/{mapRoot.rotation.eulerAngles} user={arCamera.transform.position} segment={activeSegment} crossTrack={crossTrack:F2} progress={progress:F2} remaining={RemainingWalkingMetres:F2} travelled={miniGps.DistanceTravelled:F2} arrows={activeArrows} arrowReason={arrowRejectReason} firstArrow={firstArrow} gpsAccuracy={miniGps.HorizontalAccuracy:F1} gpsDecision={miniGps.LastGpsDecision} gpsDirect={directGpsMetres:F1} rawGeo={miniGps.RawGps.latitude:F6},{miniGps.RawGps.longitude:F6} arGeo={miniGps.ArDerived.latitude:F6},{miniGps.ArDerived.longitude:F6} fusedGeo={miniGps.Fused.latitude:F6},{miniGps.Fused.longitude:F6} matchedGeo={miniGps.MapMatched.latitude:F6},{miniGps.MapMatched.longitude:F6}");
        }

        void RecordDiagnostic()
        {
            if (Time.unscaledTime - diagnosticTimer < 1f) return;
            diagnosticTimer = Time.unscaledTime;
            var c = CultureInfo.InvariantCulture;
            string F(double value) => value.ToString("F7", c);
            string M(float value) => value.ToString("F2", c);
            Vector3 p = arCamera ? arCamera.transform.position : Vector3.zero;
            string reason = arrowRejectReason.Replace(',', ';');
            diagnosticRows.Add($"{DateTime.UtcNow:O},{ARSession.state},{Input.location.status == LocationServiceStatus.Running},{F(miniGps.GpsTimestamp)},{F(miniGps.RawGps.latitude)},{F(miniGps.RawGps.longitude)},{F(miniGps.ArDerived.latitude)},{F(miniGps.ArDerived.longitude)},{F(miniGps.Fused.latitude)},{F(miniGps.Fused.longitude)},{F(miniGps.MapMatched.latitude)},{F(miniGps.MapMatched.longitude)},{M(miniGps.HorizontalAccuracy)},{F(miniGps.Altitude)},{M(miniGps.VerticalAccuracy)},{M(p.x)},{M(p.y)},{M(p.z)},{M(initialHeading)},{M(Input.compass.magneticHeading)},{M(alignment.Confidence)},{approximateAlignment},{activeSegment},{M(crossTrack)},{M(miniGps.DistanceTravelled)},{M(RemainingWalkingMetres)},{F(directGpsMetres)},{activeArrows},{reason}");
            if (diagnosticRows.Count > 1801) diagnosticRows.RemoveAt(1);
        }

        void ExportDiagnosticLog()
        {
            try
            {
                diagnosticExportPath = Path.Combine(Application.persistentDataPath,
                    "ARNav-MiniGPS-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
                File.WriteAllLines(diagnosticExportPath, diagnosticRows);
                Debug.Log("ARNav diagnostic export=" + diagnosticExportPath);
            }
            catch (Exception error)
            { diagnosticExportPath = "Export failed: " + error.Message; Debug.LogError("ARNav " + diagnosticExportPath); }
        }

        void EnsureStyles()
        {
            if (panelStyle != null) return;
            float density = Screen.dpi > 0 ? Screen.dpi : 300f;
            int font = Mathf.RoundToInt(Mathf.Clamp(density * .095f, 25f, 46f));
            panelTexture = MakeTexture(new Color(0, 0, 0, .72f));
            buttonTexture = MakeTexture(new Color(.10f, .17f, .21f, .88f));
            panelStyle = new GUIStyle(GUI.skin.box) { normal = { background = panelTexture, textColor = Color.white }, border = new RectOffset(12, 12, 12, 12) };
            buttonStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleCenter, normal = { background = buttonTexture, textColor = Color.white }, hover = { background = buttonTexture, textColor = Color.white }, active = { background = buttonTexture, textColor = Color.cyan }, border = new RectOffset(12, 12, 12, 12), fontSize = font };
            labelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, normal = { textColor = Color.white }, fontSize = font };
            titleStyle = new GUIStyle(labelStyle) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = font + 3 };
        }

        static Texture2D MakeTexture(Color color)
        {
            const int n = 32, radius = 7;
            var texture = new Texture2D(n, n, TextureFormat.RGBA32, false);
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
            {
                int dx = Mathf.Max(0, radius - x, x - (n - radius - 1));
                int dy = Mathf.Max(0, radius - y, y - (n - radius - 1));
                var c = color; if (dx * dx + dy * dy > radius * radius) c.a = 0;
                texture.SetPixel(x, y, c);
            }
            texture.Apply(); texture.wrapMode = TextureWrapMode.Clamp;
            return texture;
        }

        void OnGUI()
        {
            if (!graph || graph.rooms == null) return;
            EnsureStyles();
            float scale = Mathf.Clamp(Screen.width / 1080f, .7f, 1.4f);
            float safeTop = Screen.height - Screen.safeArea.yMax + 8 * scale;
            float safeBottom = Screen.height - Screen.safeArea.yMin - 8 * scale;
            float margin = 12 * scale, width = Mathf.Min(Screen.width - 2 * margin, 620 * scale), x = (Screen.width - width) / 2f;
            float row = Mathf.Clamp((Screen.dpi > 0 ? Screen.dpi : 300f) * .3f, 64f * scale, 145f * scale), gap = 5 * scale;
            GUI.Box(new Rect(x, safeTop, width, row * 2 + gap + 12 * scale), GUIContent.none, panelStyle);
            if (GUI.Button(new Rect(x + 6 * scale, safeTop + 6 * scale, width - 12 * scale, row), "From: " + graph.rooms[fromRoom].name + "  v", buttonStyle)) openDropdown = openDropdown == 0 ? -1 : 0;
            if (GUI.Button(new Rect(x + 6 * scale, safeTop + row + gap + 6 * scale, width - 12 * scale, row), "To: " + graph.rooms[toRoom].name + "  v", buttonStyle)) openDropdown = openDropdown == 1 ? -1 : 1;
            float bottomY = safeBottom - row - 12 * scale;
            GUI.Box(new Rect(x, bottomY, width, row + 12 * scale), GUIContent.none, panelStyle);
            if (GUI.Button(new Rect(x + 6 * scale, bottomY + 6 * scale, width * .35f, row), navigating || pendingStart ? "Stop" : "Start", buttonStyle))
            {
                if (navigating || pendingStart) StopRoute(); else StartRoute();
            }
            string remaining = navigating && !diagnostic ? (approximateAlignment ? "~" : "") + RemainingWalkingMetres.ToString("F1") + " m left" : arrived ? "Reached " + graph.rooms[toRoom].name : "Ready";
            GUI.Label(new Rect(x + width * .39f, bottomY + 6 * scale, width * .59f, row), remaining, labelStyle);
            if (!string.IsNullOrEmpty(status))
            {
                float statusHeight = Mathf.Max(38 * scale, row * .45f);
                float sy = bottomY - statusHeight - 6 * scale;
                GUI.Box(new Rect(x, sy, width, statusHeight), GUIContent.none, panelStyle);
                GUI.Label(new Rect(x + 10 * scale, sy, width - 20 * scale, statusHeight), status, labelStyle);
            }
            if (GUI.Button(new Rect(Screen.width - 35 * scale, safeTop, 28 * scale, 28 * scale), "", GUIStyle.none))
            { developerTaps++; if (developerTaps >= 5) { developerMenu = !developerMenu; developerTaps = 0; } }
            if (openDropdown >= 0)
            {
                float menuY = safeTop + row * 2 + gap + 15 * scale;
                GUI.Box(new Rect(x, menuY, width, graph.rooms.Length * (row + 2 * scale) + 12 * scale), GUIContent.none, panelStyle);
                for (int i = 0; i < graph.rooms.Length; i++) if (GUI.Button(new Rect(x + 6 * scale, menuY + 6 * scale + i * (row + 2 * scale), width - 12 * scale, row), graph.rooms[i].name, buttonStyle))
                {
                    if (openDropdown == 0) fromRoom = i; else toRoom = i;
                    openDropdown = -1; StopRoute();
                }
            }
            if (developerMenu)
            {
                float dy = safeTop + row * 2 + 22 * scale;
                GUI.Box(new Rect(x, dy, width, 8 * row + 24 * scale), GUIContent.none, panelStyle);
                GUI.Label(new Rect(x + 8 * scale, dy + 4 * scale, width - 16 * scale, row), "Developer diagnostics", titleStyle);
                string[] names = { "Single floor arrow", "Straight path", "90 degree turn", "Curved path", "Heading", "Corridor geometry" };
                for (int i = 0; i < names.Length; i++) if (GUI.Button(new Rect(x + 8 * scale, dy + (i + 1) * row + 4 * scale, width - 16 * scale, row - 2 * scale), names[i], buttonStyle)) RunDiagnostic(i);
                if (GUI.Button(new Rect(x + 8 * scale, dy + 7 * row + 4 * scale, width - 16 * scale, row - 2 * scale), "MiniGPS diagnostics", buttonStyle))
                { diagnosticsOverlay = true; developerMenu = false; }
            }
            if (diagnosticsOverlay)
            {
                float dy = safeTop + row * 2 + 22 * scale;
                float height = 11 * row + 20 * scale;
                GUI.Box(new Rect(x, dy, width, height), GUIContent.none, panelStyle);
                string details = $"MiniGPS  ({miniGps.LastGpsDecision})\n" +
                    $"Raw: {miniGps.RawGps.latitude:F7}, {miniGps.RawGps.longitude:F7}\n" +
                    $"AR: {miniGps.ArDerived.latitude:F7}, {miniGps.ArDerived.longitude:F7}\n" +
                    $"Fused: {miniGps.Fused.latitude:F7}, {miniGps.Fused.longitude:F7}\n" +
                    $"Matched: {miniGps.MapMatched.latitude:F7}, {miniGps.MapMatched.longitude:F7}\n" +
                    $"GPS {Input.location.status} +/-{miniGps.HorizontalAccuracy:F1} m alt {miniGps.Altitude:F1} m +/-{miniGps.VerticalAccuracy:F1}\n" +
                    $"AR XYZ: {arCamera.transform.position}\n" +
                    $"Heading: {initialHeading:F0} -> {Input.compass.magneticHeading:F0}  align {alignment.Confidence:F2}\n" +
                    $"Segment {activeSegment} cross {crossTrack:F2} m travelled {miniGps.DistanceTravelled:F1} m\n" +
                    $"Walk {RemainingWalkingMetres:F1} m direct {directGpsMetres:F1} m\n" +
                    $"Arrows {activeArrows} reason {arrowRejectReason}\n" +
                    $"Tracking {ARSession.state}  floor provisional {floor.IsProvisional}\n" +
                    diagnosticExportPath;
                GUI.Label(new Rect(x + 8 * scale, dy + 4 * scale, width - 16 * scale, height - row * 1.5f), details, labelStyle);
                if (GUI.Button(new Rect(x + 8 * scale, dy + height - row, width * .48f, row - 8 * scale), "Export CSV", buttonStyle)) ExportDiagnosticLog();
                if (GUI.Button(new Rect(x + width * .52f, dy + height - row, width * .46f, row - 8 * scale), "Close", buttonStyle)) diagnosticsOverlay = false;
            }
        }
    }
}
