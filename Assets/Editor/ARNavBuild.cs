using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ARNav;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;

public static class ARNavBuild
{
    const string SourceScene = "Assets/LegacySource/Scenes/SampleScene.unity";
    const string OutputScene = "Assets/ARNAV/ARNav.unity";
    const string GraphAsset = "Assets/ARNAV/EcoleCorridorGraph.asset";
    const string PrefabAsset = "Assets/ARNAV/CyanFloorArrow.prefab";
    static readonly string[] RoomNames = { "ELT 3", "ELT 4", "ELT 5", "ELT 6", "ELT 7", "ECR 17", "ECR 18" };
    static readonly double[] Lat = { 17.568226, 17.568120, 17.568064, 17.568094, 17.568135, 17.568068, 17.568465 };
    static readonly double[] Lon = { 78.436297, 78.436189, 78.436031, 78.435895, 78.435756, 78.435718, 78.436082 };

    public static void Generate()
    {
        var source = EditorSceneManager.OpenScene(SourceScene, OpenSceneMode.Single);
        var all = UnityEngine.Object.FindObjectsByType<Transform>();
        var roomTransforms = RoomNames.Select(n => all.FirstOrDefault(t => t.name == n)).ToArray();
        if (roomTransforms.Any(t => !t)) throw new Exception("Legacy scene is missing a classroom entrance point.");
        var tri = NavMesh.CalculateTriangulation();
        if (tri.indices.Length == 0) throw new Exception("Legacy walkable NavMesh did not load; cannot author corridor graph.");

        var nodes = new List<GraphNode>(); var edges = new List<GraphEdge>();
        int AddNode(Vector3 p, string label = "")
        {
            p.y = 0;
            for (int i = 0; i < nodes.Count; i++) if (Vector3.Distance(nodes[i].position, p) < .08f)
            {
                if (label.Length > 0) nodes[i] = new GraphNode { position = nodes[i].position, label = label };
                return i;
            }
            nodes.Add(new GraphNode { position = p, label = label }); return nodes.Count - 1;
        }
        void AddEdge(int a, int b)
        {
            if (a == b || edges.Any(e => e.a == a && e.b == b || e.a == b && e.b == a)) return;
            edges.Add(new GraphEdge { a = a, b = b, length = Vector3.Distance(nodes[a].position, nodes[b].position) });
        }
        var rooms = new GeoRoom[7]; var sampled = new Vector3[7];
        for (int i = 0; i < 7; i++)
        {
            if (!NavMesh.SamplePosition(roomTransforms[i].position, out var hit, 2f, NavMesh.AllAreas)) throw new Exception("Room is off NavMesh: " + RoomNames[i]);
            sampled[i] = hit.position;
            rooms[i] = new GeoRoom { name = RoomNames[i], latitude = Lat[i], longitude = Lon[i], node = AddNode(sampled[i], RoomNames[i]) };
        }
        int routes = 0;
        for (int a = 0; a < 7; a++) for (int b = a + 1; b < 7; b++)
        {
            var navPath = new NavMeshPath();
            if (!NavMesh.CalculatePath(sampled[a], sampled[b], NavMesh.AllAreas, navPath) || navPath.status != NavMeshPathStatus.PathComplete || navPath.corners.Length < 2)
                throw new Exception("No complete corridor path: " + RoomNames[a] + " → " + RoomNames[b]);
            var ids = new List<int> { rooms[a].node };
            foreach (var p in navPath.corners) ids.Add(AddNode(p));
            ids.Add(rooms[b].node);
            for (int k = 1; k < ids.Count; k++) AddEdge(ids[k - 1], ids[k]);
            routes++;
        }
        // The source NavMesh's direct ECR 17–18 corner path hugs z=-2.2, the
        // corridor boundary. Its documented walkable strip is z=-2.2..0.
        // Route along the strip centre so the complete arrow fits.
        edges.RemoveAll(e => e.a == rooms[5].node && e.b == rooms[6].node || e.a == rooms[6].node && e.b == rooms[5].node);
        float ecrCentreZ = (-2.2f + 0f) * .5f;
        int ecr17Centre = AddNode(new Vector3(sampled[5].x, 0, ecrCentreZ), "ECR 17 corridor centre");
        int ecr18Centre = AddNode(new Vector3(sampled[6].x, 0, ecrCentreZ), "ECR 18 corridor centre");
        AddEdge(rooms[5].node, ecr17Centre);
        AddEdge(ecr17Centre, ecr18Centre);
        AddEdge(ecr18Centre, rooms[6].node);
        var graph = AssetDatabase.LoadAssetAtPath<RouteGraph>(GraphAsset);
        if (!graph) { graph = ScriptableObject.CreateInstance<RouteGraph>(); AssetDatabase.CreateAsset(graph, GraphAsset); }
        graph.rooms = rooms; graph.nodes = nodes.ToArray(); graph.edges = edges.ToArray();
        graph.walkableVertices = tri.vertices.Select(v => new Vector2(v.x, v.z)).ToArray();
        graph.walkableTriangles = tri.indices.ToArray();
        EditorUtility.SetDirty(graph); AssetDatabase.SaveAssets();
        if (!graph.ValidEdges()) throw new Exception("Graph edge validation failed.");
        int directed = 0;
        for (int a = 0; a < 7; a++) for (int b = 0; b < 7; b++) if (a != b)
        {
            if (!graph.TryPath(rooms[a].node, rooms[b].node, out var path) || path.Count < 2) throw new Exception("A* failed " + RoomNames[a] + " → " + RoomNames[b]);
            directed++;
        }
        Debug.Log($"ARNav graph: {nodes.Count} nodes, {edges.Count} validated authored segments, {routes} NavMesh source paths, {directed} directed A* routes.");

        var origin = source.GetRootGameObjects().FirstOrDefault(g => g.name == "XR Origin");
        var session = source.GetRootGameObjects().FirstOrDefault(g => g.name == "AR Session");
        if (!origin || !session) throw new Exception("Legacy AR tracking hierarchy is missing.");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        SceneManager.MoveGameObjectToScene(origin, scene);
        SceneManager.MoveGameObjectToScene(session, scene);
        SceneManager.SetActiveScene(scene);
        EditorSceneManager.CloseScene(source, true);
        var camera = origin.GetComponentInChildren<Camera>(true);
        if (!camera || !camera.GetComponent<ARCameraManager>() || !camera.GetComponent<ARCameraBackground>() || !session.GetComponent<ARSession>())
            throw new Exception("AR camera/session components did not survive scene extraction.");
        var planes = origin.GetComponent<ARPlaneManager>();
        if (!planes) planes = origin.AddComponent<ARPlaneManager>();
        planes.requestedDetectionMode = PlaneDetectionMode.Horizontal | PlaneDetectionMode.Vertical;
        var raycasts = origin.GetComponent<ARRaycastManager>();
        if (!raycasts) raycasts = origin.AddComponent<ARRaycastManager>();
        camera.tag = "MainCamera";
        camera.cullingMask = -1;
        camera.nearClipPlane = .05f;
        var prefab = MakeArrowPrefab();
        var app = new GameObject("ARNav Controller").AddComponent<ARNavController>();
        app.graph = graph; app.arCamera = camera; app.planeManager = planes; app.raycastManager = raycasts;
        app.cameraManager = camera.GetComponent<ARCameraManager>(); app.arrowPrefab = prefab;
        if (scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Camera>(true)).Count() != 1)
            throw new Exception("The AR scene must contain exactly one camera.");
        EditorSceneManager.SaveScene(scene, OutputScene);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(OutputScene, true) };
        var rp = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>("Assets/LegacySource/Settings/Mobile_RPAsset.asset");
        if (!rp) throw new Exception("The original AR URP pipeline is missing.");
        GraphicsSettings.defaultRenderPipeline = rp;
        int selectedQuality = QualitySettings.GetQualityLevel();
        for (int quality = 0; quality < QualitySettings.names.Length; quality++)
        {
            QualitySettings.SetQualityLevel(quality, false);
            QualitySettings.renderPipeline = rp;
        }
        QualitySettings.SetQualityLevel(selectedQuality, false);
        var xrAssets = AssetDatabase.LoadAllAssetsAtPath("Assets/LegacySource/XR/XRGeneralSettingsPerBuildTarget.asset");
        var manager = xrAssets.OfType<XRManagerSettings>().FirstOrDefault();
        if (!manager || manager.activeLoaders.Count == 0 || manager.activeLoaders[0].GetType().Name != "ARCoreLoader")
            throw new Exception("Android ARCore XR loader is not configured.");
        manager.automaticLoading = true;
        manager.automaticRunning = true;
        EditorUtility.SetDirty(manager);
        PlayerSettings.companyName = "Mahindra University";
        PlayerSettings.productName = "ARNav";
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel26;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
        var arSettings = AssetDatabase.LoadAssetAtPath<UnityEditor.XR.ARCore.ARCoreSettings>("Assets/LegacySource/XR/Settings/ARCoreSettings.asset");
        if (!arSettings) throw new Exception("ARCore settings asset is missing.");
        arSettings.requirement = UnityEditor.XR.ARCore.ARCoreSettings.Requirement.Required;
        arSettings.depth = UnityEditor.XR.ARCore.ARCoreSettings.Requirement.Optional;
        UnityEditor.XR.ARCore.ARCoreSettings.currentSettings = arSettings;
        PlayerSettings.applicationIdentifier = "com.mahindrauniversity.arnav";
        AssetDatabase.SaveAssets();
        Debug.Log("ARNav scene and arrow prefab created: " + OutputScene);
    }

    static GameObject MakeArrowPrefab()
    {
        const string meshPath = "Assets/ARNAV/CyanArrowMesh.asset";
        const string matPath = "Assets/ARNAV/CyanArrowUnlit.mat";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
        if (!mesh)
        {
            mesh = new Mesh { name = "Solid floor arrow (+Z forward)" };
            // Two solid extruded parts: shaft rectangle and triangular head. Top and bottom faces remain visible.
            var verts = new List<Vector3>(); var tris = new List<int>();
            void Prism(Vector2[] shape)
            {
                int first = verts.Count;
                foreach (var p in shape) verts.Add(new Vector3(p.x, .018f, p.y));
                foreach (var p in shape) verts.Add(new Vector3(p.x, 0, p.y));
                int n = shape.Length;
                for (int i = 1; i < n - 1; i++) { tris.Add(first); tris.Add(first + i + 1); tris.Add(first + i); tris.Add(first + n); tris.Add(first + n + i); tris.Add(first + n + i + 1); }
                for (int i = 0; i < n; i++) { int j = (i + 1) % n; tris.Add(first + i); tris.Add(first + j); tris.Add(first + n + j); tris.Add(first + i); tris.Add(first + n + j); tris.Add(first + n + i); }
            }
            Prism(new[] { new Vector2(-.12f, -.30f), new Vector2(.12f, -.30f), new Vector2(.12f, .12f), new Vector2(-.12f, .12f) });
            Prism(new[] { new Vector2(-.29f, .08f), new Vector2(.29f, .08f), new Vector2(0, .43f) });
            mesh.SetVertices(verts); mesh.SetTriangles(tris, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, meshPath);
        }
        var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
        if (!mat)
        {
            var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            if (!shader) throw new Exception("No unlit shader is available for arrows.");
            mat = new Material(shader) { name = "Bright cyan unlit" };
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", new Color(.02f, 1f, .84f, 1f));
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", new Color(.02f, 1f, .84f, 1f));
            AssetDatabase.CreateAsset(mat, matPath);
        }
        var obj = new GameObject("CyanFloorArrow", typeof(MeshFilter), typeof(MeshRenderer));
        obj.GetComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = obj.GetComponent<MeshRenderer>(); renderer.sharedMaterial = mat;
        renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false;
        var prefab = PrefabUtility.SaveAsPrefabAsset(obj, PrefabAsset);
        UnityEngine.Object.DestroyImmediate(obj);
        return prefab;
    }

    public static void BuildApk()
    {
        Generate();
        Directory.CreateDirectory("Builds/Android");
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { OutputScene }, locationPathName = "Builds/Android/ARNav.apk",
            target = BuildTarget.Android, options = BuildOptions.None
        });
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("APK build failed: " + report.summary.result);
        Debug.Log("ARNav.apk built, bytes=" + report.summary.totalSize);
    }
}
