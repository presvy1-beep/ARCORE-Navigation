using System;
using System.IO;
using System.Linq;
using System.Text;
using ARNav;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.Management;
using UnityEngine.XR.ARSubsystems;

public static class ARNavAudit
{
    public static void Run()
    {
        var output = new StringBuilder();
        void Check(bool condition, string name)
        {
            output.AppendLine((condition ? "PASS " : "FAIL ") + name);
            if (!condition) throw new Exception(name);
        }
        var scene = EditorSceneManager.OpenScene("Assets/ARNAV/ARNav.unity");
        var app = UnityEngine.Object.FindAnyObjectByType<ARNavController>();
        Check(app && app.graph && app.arrowPrefab && app.arCamera && app.planeManager && app.raycastManager && app.cameraManager, "scene references");
        Check(UnityEngine.Object.FindAnyObjectByType<ARSession>(), "AR session");
        Check(app.arCamera.GetComponent<ARCameraManager>() && app.arCamera.GetComponent<ARCameraBackground>(), "AR camera and background");
        Check(UnityEngine.Object.FindObjectsByType<Camera>().Length == 1, "one AR camera only");
        Check((app.planeManager.requestedDetectionMode & PlaneDetectionMode.Horizontal) != 0, "horizontal floor detection");
        Check((app.planeManager.requestedDetectionMode & PlaneDetectionMode.Vertical) != 0, "vertical plane detection");
        var xrManager = AssetDatabase.LoadAllAssetsAtPath("Assets/LegacySource/XR/XRGeneralSettingsPerBuildTarget.asset").OfType<XRManagerSettings>().FirstOrDefault();
        Check(xrManager && xrManager.automaticLoading && xrManager.automaticRunning && xrManager.activeLoaders.Any(l => l.GetType().Name == "ARCoreLoader"), "automatic ARCore XR loader lifecycle");
        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/LegacySource/Settings/Mobile_RPAsset.asset");
        var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/LegacySource/Settings/Mobile_Renderer.asset");
        Check(pipeline && GraphicsSettings.defaultRenderPipeline == pipeline && rendererData && rendererData.rendererFeatures.Any(f => f is ARBackgroundRendererFeature), "active AR background renderer feature");
        Check(QualitySettings.renderPipeline == pipeline, "active quality uses AR renderer");
        Check(app.graph.rooms.Length == 7 && app.graph.ValidEdges(), "seven rooms and valid graph edges");
        Check(app.graph.walkableTriangles != null && app.graph.walkableTriangles.Length >= 3, "walkable corridor polygon asset");
        Check(RouteGraph.LocalMetres(17.568226, 78.436297).x == 0 && RouteGraph.LocalMetres(17.568226, 78.436297).y == 0, "geographic origin");
        Check(RouteGraph.LocalMetres(17.568226, 78.436307).x > 1 && Math.Abs(RouteGraph.LocalMetres(17.568226, 78.436307).y) < .01, "longitude maps east to +X");
        Check(RouteGraph.LocalMetres(17.568236, 78.436297).y > 1 && Math.Abs(RouteGraph.LocalMetres(17.568236, 78.436297).x) < .01, "latitude maps north to +Z");
        var roundTrip = RouteGraph.FromLocalMetres(12.3, -4.5);
        var roundTripMetric = RouteGraph.LocalMetres(roundTrip.latitude, roundTrip.longitude);
        Check(Math.Abs(roundTripMetric.x - 12.3) < .001 && Math.Abs(roundTripMetric.y + 4.5) < .001,
            "double precision East/North to geographic round trip");
        Check(Math.Abs(RouteGraph.HaversineMetres(0, 0, 0, 1) - 111195) < 100, "Haversine distance in metres");
        var mapNorth = AutomaticAlignment.AuthoredMapNorth(app.graph);
        Check(mapNorth.sqrMagnitude > .99f && Math.Abs(mapNorth.y) < .001f, "authored map north in XZ plane");
        Vector3 demoMapDirection = (app.graph.nodes[app.graph.rooms[1].node].position -
            app.graph.nodes[app.graph.rooms[0].node].position).normalized;
        Vector3 demoFacing = Quaternion.AngleAxis(70f, Vector3.up) * demoMapDirection;
        float fallbackYaw = Vector3.SignedAngle(demoMapDirection, demoFacing, Vector3.up);
        Check(AutomaticAlignment.AgreesWithFacing(demoMapDirection, fallbackYaw, demoFacing) &&
            !AutomaticAlignment.AgreesWithFacing(demoMapDirection, fallbackYaw + 90f, demoFacing),
            "facing fallback aligns first corridor segment and detects incorrect initial yaw");
        foreach (float yaw in new[] { 0f, 90f, 180f, 270f })
        {
            var deviceTop = Quaternion.AngleAxis(yaw, Vector3.up) * Vector3.forward;
            Check(Vector3.Angle(AutomaticAlignment.NorthWorldFromDeviceTop(deviceTop, yaw), Vector3.forward) < .01f, "compass heading conversion " + yaw);
            Check(Math.Abs(Mathf.DeltaAngle(AutomaticAlignment.MapYawFromNorth(mapNorth, Quaternion.AngleAxis(yaw, Vector3.up) * mapNorth), yaw)) < .01f, "map yaw " + yaw);
        }
        Check(!FloorEstimator.PlausibleFloor(2f, .55f, 1f) && FloorEstimator.PlausibleFloor(3f, 1.5f, 1f), "floor rejects desk height");
        var provisionalFloor = new FloorEstimator();
        provisionalFloor.BeginAtCamera(3.2f, app.assumedPhoneHeight);
        Check(provisionalFloor.Ready && provisionalFloor.IsProvisional && Math.Abs(provisionalFloor.Height - 1.8f) < .001f,
            "zero planes: start pose supplies provisional floor 1.4 m below phone");
        provisionalFloor.Update(null, null, null);
        Check(Math.Abs(provisionalFloor.Height - 1.8f) < .001f, "phone movement and no planes do not move floor");
        Check(Math.Abs(FloorEstimator.RefineHeight(1.8f, 2.2f, 1f) - 1.92f) < .001f,
            "late floor measurement refines without a jump");
        Check(ARNavController.CanEstablishRoute(true, true, true) && !ARNavController.CanEstablishRoute(false, true, true),
            "production start requires tracking, captured pose and heading but not a plane or GPS");
        var testRoute = new[] { Vector3.zero, new Vector3(5, 0, 0), new Vector3(5, 0, 5) };
        var testLengths = new[] { 0f, 5f, 10f };
        float straight = RouteProgress.Project(testRoute, testLengths, new Vector3(2, 0, 0), 0, out float straightOffset, out int straightSegment);
        Check(Math.Abs(straight - 2) < .01f && straightOffset < .01f && straightSegment == 1, "straight walking distance");
        float turn = RouteProgress.Project(testRoute, testLengths, new Vector3(5, 0, 2), straight, out float turnOffset, out int turnSegment);
        Check(Math.Abs(turn - 7) < .01f && turnOffset < .01f && turnSegment == 2, "90-degree turn progress");
        float reverse = RouteProgress.Project(testRoute, testLengths, new Vector3(4, 0, 0), turn, out _, out _);
        Check(Math.Abs(reverse - 4) < .01f, "reverse walking decreases progress");
        float accumulated = 0; int matchedSegment = 1;
        for (int step = 1; step <= 20; step++)
            accumulated = RouteProgress.Match(testRoute, testLengths, new Vector3(step * .05f, 0, .25f),
                accumulated, matchedSegment, out _, out matchedSegment);
        Check(Math.Abs(accumulated - 1f) < .02f, "small AR tracking steps accumulate into walking distance");
        float lateralStep = RouteProgress.Match(testRoute, testLengths, new Vector3(1.2f, 0, .7f),
            accumulated, matchedSegment, out float slightCrossTrack, out matchedSegment);
        Check(Math.Abs(lateralStep - 1.2f) < .02f && slightCrossTrack < app.offRouteThreshold,
            "small lateral deviation keeps corridor progress");
        float deviation = 0;
        for (int i = 0; i < 10; i++) deviation = RouteProgress.DeviationSeconds(deviation, .8f, app.offRouteThreshold, .1f);
        Check(deviation == 0, "small corridor motion does not trigger off-route");
        for (int i = 0; i < 25; i++) deviation = RouteProgress.DeviationSeconds(deviation, 4f, app.offRouteThreshold, .1f);
        Check(deviation >= app.offRouteDwellSeconds, "sustained genuine off-route movement is detected");
        var mini = new MiniGpsService();
        const double gpsNow = 1000d;
        mini.Begin(app.graph.rooms[0], Vector3.zero, 90f, mapNorth);
        Vector3 worldEast = Quaternion.AngleAxis(90f, Vector3.up) *
            (Quaternion.FromToRotation(Vector3.forward, mapNorth) * new Vector3(2f, 0, 0));
        mini.UpdateAr(worldEast);
        var arMetres = RouteGraph.LocalMetres(mini.ArDerived.latitude, mini.ArDerived.longitude);
        Check(Math.Abs(arMetres.x - 2d) < .02 && Math.Abs(arMetres.y) < .02,
            "ARCore displacement maps through yaw and authored axes to geographical east");
        var jumpedGps = RouteGraph.FromLocalMetres(30, 0);
        mini.IngestGps(new GpsReading { latitude = jumpedGps.latitude, longitude = jumpedGps.longitude,
            horizontalAccuracy = 3, timestamp = gpsNow }, gpsNow);
        Check(mini.LastGpsDecision.StartsWith("rejected") &&
            RouteGraph.HaversineMetres(mini.ArDerived.latitude, mini.ArDerived.longitude,
                mini.Fused.latitude, mini.Fused.longitude) < .01,
            "inaccurate indoor GPS jump cannot teleport AR position");
        var nearbyGps = RouteGraph.FromLocalMetres(3, 0);
        mini.IngestGps(new GpsReading { latitude = nearbyGps.latitude, longitude = nearbyGps.longitude,
            horizontalAccuracy = 3, timestamp = gpsNow + 1 }, gpsNow + 1);
        mini.UpdateAr(worldEast);
        Check(mini.LastGpsDecision.StartsWith("small") &&
            RouteGraph.HaversineMetres(mini.ArDerived.latitude, mini.ArDerived.longitude,
                mini.Fused.latitude, mini.Fused.longitude) < 1,
            "consistent GPS makes only a bounded small correction");
        RouteProgress.Project(testRoute, testLengths, new Vector3(2, 0, 3), straight, out float offRoute, out _);
        Check(offRoute >= 2.9f, "off-route distance");
        Check(!RouteProgress.ShouldArrive(0, 0, 4, 3, 1) && !RouteProgress.ShouldArrive(.5f, 0, .5f, .5f, 1) &&
            RouteProgress.ShouldArrive(.5f, 0, .5f, 2.1f, 1), "arrival requires route progress, position and dwell");
        var alignment = new AutomaticAlignment();
        var sensor = new GameObject("Audit pose").transform;
        sensor.rotation = Quaternion.Euler(45, 0, 0);
        alignment.Begin(app.graph, Vector3.zero, app.graph.nodes[1].position - app.graph.nodes[0].position);
        Check(!alignment.Update(sensor, null, 0, -1), "parallel wall without heading does not resolve 180-degree ambiguity");
        for (int i = 0; i < 10; i++) alignment.Update(sensor, null, i % 2 == 0 ? 3f : 4f, 2f);
        Check(alignment.Ready, "stable accurate compass locks heading without wall or walking");
        float expectedYaw = AutomaticAlignment.MapYawFromNorth(mapNorth, AutomaticAlignment.NorthWorldFromDeviceTop(sensor.up, 3.5f));
        Vector3 startDirection = (app.graph.nodes[1].position - app.graph.nodes[0].position).normalized;
        alignment.Begin(app.graph, Vector3.zero, app.graph.nodes[1].position - app.graph.nodes[0].position);
        sensor.position = Quaternion.AngleAxis(expectedYaw, Vector3.up) * startDirection * 2.5f;
        for (int i = 0; i < 10; i++) alignment.Update(sensor, null, i % 2 == 0 ? 3f : 4f, 2f);
        Check(alignment.Ready, "compass plus observed movement establishes heading");
        float lockedYaw = alignment.YawDegrees;
        alignment.Update(sensor, null, 180f, 2f);
        Check(Math.Abs(Mathf.DeltaAngle(lockedYaw, alignment.YawDegrees)) < .01f, "noisy heading cannot rotate locked map");
        sensor.rotation = Quaternion.Euler(45, 90, 0);
        alignment.Update(sensor, null, 93.5f, 2f);
        Check(Math.Abs(Mathf.DeltaAngle(lockedYaw, alignment.YawDegrees)) < .01f,
            "phone rotation cannot rotate locked map");
        UnityEngine.Object.DestroyImmediate(sensor.gameObject);
        var noisy = new AutomaticAlignment();
        var noisySensor = new GameObject("Noisy heading pose").transform;
        noisySensor.rotation = Quaternion.Euler(45, 0, 0);
        noisy.Begin(app.graph, Vector3.zero, app.graph.nodes[1].position - app.graph.nodes[0].position);
        for (int i = 0; i < 20; i++) noisy.Update(noisySensor, null, i % 2 == 0 ? 10f : 30f, 4f);
        Check(!noisy.Ready, "noisy compass does not lock heading");
        UnityEngine.Object.DestroyImmediate(noisySensor.gameObject);
        Check(app.graph.TryPath(app.graph.rooms[2].node, app.graph.rooms[3].node, out var demoPath), "ELT 5 to ELT 6 route exists");
        int demoArrows = 0; float demoDistance = 0;
        for (int i = 1; i < demoPath.Count && demoDistance < 8f; i++)
        {
            Vector3 a = app.graph.nodes[demoPath[i - 1]].position, b = app.graph.nodes[demoPath[i]].position;
            float segmentLength = Vector3.Distance(a, b);
            for (float step = .8f; step < segmentLength - .3f && demoDistance + step < 8f; step += app.arrowSpacing)
                if (app.graph.ContainsArrowFootprint(a + (b - a).normalized * step, b - a,
                    .29f * .7f, .43f * .7f, app.wallClearance)) demoArrows++;
            demoDistance += segmentLength;
        }
        Check(demoArrows > 0, "ELT 5 to ELT 6 has safe upcoming production arrow positions");
        int count = 0;
        for (int a = 0; a < 7; a++) for (int b = 0; b < 7; b++) if (a != b)
        {
            Check(app.graph.TryPath(app.graph.rooms[a].node, app.graph.rooms[b].node, out var path) && path.Count >= 2,
                app.graph.rooms[a].name + " -> " + app.graph.rooms[b].name);
            float length = 0; int safeArrowPositions = 0;
            for (int i = 1; i < path.Count; i++)
            {
                Vector3 p = app.graph.nodes[path[i - 1]].position, q = app.graph.nodes[path[i]].position;
                float segmentLength = Vector3.Distance(p, q);
                for (float t = .8f; t < segmentLength - .3f; t += 1f)
                    if (app.graph.ContainsArrowFootprint(p + (q - p).normalized * t, q - p, .29f * .7f, .43f * .7f, app.wallClearance)) safeArrowPositions++;
                length += segmentLength;
            }
            Check(length > 1f && safeArrowPositions > 0, "walkable route with arrow footprint " + app.graph.rooms[a].name + " -> " + app.graph.rooms[b].name);
            count++;
        }
        var filter = app.arrowPrefab.GetComponent<MeshFilter>();
        var render = app.arrowPrefab.GetComponent<MeshRenderer>();
        Check(filter && filter.sharedMesh && render && render.sharedMaterial, "arrow prefab components");
        Check(filter.sharedMesh.bounds.max.z > .4f && filter.sharedMesh.bounds.min.z < -.2f, "arrow mesh points along +Z");
        Check(render.sharedMaterial.shader.name.Contains("Unlit"), "bright unlit material");
        var color = render.sharedMaterial.HasProperty("_BaseColor") ? render.sharedMaterial.GetColor("_BaseColor") : render.sharedMaterial.color;
        Check(color.g > .8f && color.b > .7f && color.a > .95f, "cyan material visibility");
        var vertices = filter.sharedMesh.vertices; var triangles = filter.sharedMesh.triangles;
        Vector3 faceNormal = Vector3.Cross(vertices[triangles[1]] - vertices[triangles[0]], vertices[triangles[2]] - vertices[triangles[0]]).normalized;
        Check(faceNormal.y > .8f, "top faces point toward camera");
        Check((app.arCamera.cullingMask & (1 << app.arrowPrefab.layer)) != 0, "camera arrow culling");
        Check(app.arrowPrefab.transform.localScale == Vector3.one, "arrow prefab scale");
        Check(app.arrowFloorOffset >= .03f && app.arrowFloorOffset <= .05f, "arrow floor height");
        Check(app.arrowSpacing >= .8f && app.arrowSpacing <= 1.2f, "arrow spacing");
        var instance = UnityEngine.Object.Instantiate(app.arrowPrefab);
        Check(instance.activeSelf && instance.GetComponent<Renderer>().enabled, "arrow object activation");
        UnityEngine.Object.DestroyImmediate(instance);
        var graph = app.graph;
        EditorSceneManager.OpenScene("Assets/LegacySource/Scenes/SampleScene.unity");
        int checkedEdges = 0;
        int blockedEdges = 0;
        foreach (var edge in graph.edges)
        {
            Vector3 a = graph.nodes[edge.a].position + Vector3.up * 9f;
            Vector3 b = graph.nodes[edge.b].position + Vector3.up * 9f;
            Vector3 direction = (b - a).normalized;
            float inset = Math.Min(.15f, edge.length * .2f);
            a += direction * inset; b -= direction * inset;
            bool sampledA = NavMesh.SamplePosition(a, out var ah, .2f, NavMesh.AllAreas);
            bool sampledB = NavMesh.SamplePosition(b, out var bh, .2f, NavMesh.AllAreas);
            bool hit = !sampledA || !sampledB || NavMesh.Raycast(ah.position, bh.position, out _, NavMesh.AllAreas);
            if (hit) { output.AppendLine("BLOCKED segment " + checkedEdges + " nodes " + edge.a + "->" + edge.b); blockedEdges++; }
            checkedEdges++;
        }
        output.AppendLine("Automated walkable segments: " + checkedEdges);
        output.AppendLine("Blocked segments: " + blockedEdges);
        output.AppendLine("Automated directed routes: " + count);
        output.AppendLine("Physical AR tracking, camera feed, floor height, arrow stability, and wall alignment require device testing.");
        Directory.CreateDirectory("Builds");
        File.WriteAllText("Builds/automated-audit.txt", output.ToString());
        Debug.Log(output.ToString());
        if (blockedEdges != 0) throw new Exception("Graph contains blocked corridor segments: " + blockedEdges);
    }
}
