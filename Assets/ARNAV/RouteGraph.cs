using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARNav
{
    [Serializable] public struct GeoRoom
    {
        public string name;
        public double latitude;
        public double longitude;
        public int node;
    }

    [Serializable] public struct GraphNode
    {
        public Vector3 position;
        public string label;
    }

    [Serializable] public struct GraphEdge
    {
        public int a;
        public int b;
        public float length;
    }

    [CreateAssetMenu(menuName = "ARNav/Route Graph")]
    public sealed class RouteGraph : ScriptableObject
    {
        public GeoRoom[] rooms;
        public GraphNode[] nodes;
        public GraphEdge[] edges;
        public Vector2[] walkableVertices;
        public int[] walkableTriangles;

        public static Vector2d LocalMetres(double latitude, double longitude)
        {
            const double originLat = 17.568226;
            const double originLon = 78.436297;
            double east = (longitude - originLon) * Math.Cos(originLat * Math.PI / 180d) * 111319.49079327357d;
            double north = (latitude - originLat) * 111319.49079327357d;
            return new Vector2d(east, north);
        }

        public static GeoPoint FromLocalMetres(double east, double north)
        {
            const double originLat = 17.568226;
            const double originLon = 78.436297;
            const double metresPerDegree = 111319.49079327357d;
            return new GeoPoint(originLat + north / metresPerDegree,
                originLon + east / (Math.Cos(originLat * Math.PI / 180d) * metresPerDegree));
        }

        public static double HaversineMetres(double latitudeA, double longitudeA, double latitudeB, double longitudeB)
        {
            const double radius = 6371008.8d;
            double aLat = latitudeA * Math.PI / 180d, bLat = latitudeB * Math.PI / 180d;
            double dLat = (latitudeB - latitudeA) * Math.PI / 180d;
            double dLon = (longitudeB - longitudeA) * Math.PI / 180d;
            double h = Math.Pow(Math.Sin(dLat / 2d), 2d) + Math.Cos(aLat) * Math.Cos(bLat) * Math.Pow(Math.Sin(dLon / 2d), 2d);
            return 2d * radius * Math.Asin(Math.Min(1d, Math.Sqrt(h)));
        }

        public bool ContainsWalkable(Vector2 p)
        {
            if (walkableVertices == null || walkableTriangles == null) return false;
            for (int i = 0; i + 2 < walkableTriangles.Length; i += 3)
            {
                Vector2 a = walkableVertices[walkableTriangles[i]], b = walkableVertices[walkableTriangles[i + 1]], c = walkableVertices[walkableTriangles[i + 2]];
                float s1 = Cross(b - a, p - a), s2 = Cross(c - b, p - b), s3 = Cross(a - c, p - c);
                if ((s1 >= -.002f && s2 >= -.002f && s3 >= -.002f) || (s1 <= .002f && s2 <= .002f && s3 <= .002f)) return true;
            }
            return false;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        public bool ContainsArrowFootprint(Vector3 centre, Vector3 forward, float halfWidth, float halfLength, float wallClearance)
        {
            var dir = new Vector2(forward.x, forward.z).normalized;
            var right = new Vector2(dir.y, -dir.x);
            var middle = new Vector2(centre.x, centre.z);
            float w = halfWidth + wallClearance, l = halfLength + wallClearance;
            if (!ContainsWalkable(middle)) return false;
            for (int i = 0; i <= 8; i++)
            {
                float t = i / 4f - 1f;
                if (!ContainsWalkable(middle + dir * l + right * w * t) ||
                    !ContainsWalkable(middle - dir * l + right * w * t) ||
                    !ContainsWalkable(middle + right * w + dir * l * t) ||
                    !ContainsWalkable(middle - right * w + dir * l * t)) return false;
            }
            return true;
        }

        public bool TryPath(int start, int end, out List<int> path)
        {
            path = new List<int>();
            if (nodes == null || edges == null || start < 0 || end < 0 || start >= nodes.Length || end >= nodes.Length) return false;
            int n = nodes.Length;
            var cost = new float[n]; var parent = new int[n]; var closed = new bool[n];
            for (int i = 0; i < n; i++) { cost[i] = float.PositiveInfinity; parent[i] = -1; }
            cost[start] = 0;
            for (int iter = 0; iter < n; iter++)
            {
                int best = -1; float score = float.PositiveInfinity;
                for (int i = 0; i < n; i++) if (!closed[i] && cost[i] < float.PositiveInfinity)
                {
                    float f = cost[i] + Vector3.Distance(nodes[i].position, nodes[end].position);
                    if (f < score) { score = f; best = i; }
                }
                if (best < 0) break;
                if (best == end) { for (int p = end; p >= 0; p = parent[p]) path.Add(p); path.Reverse(); return true; }
                closed[best] = true;
                foreach (var e in edges)
                {
                    int next = e.a == best ? e.b : e.b == best ? e.a : -1;
                    if (next < 0 || closed[next]) continue;
                    float candidate = cost[best] + e.length;
                    if (candidate < cost[next]) { cost[next] = candidate; parent[next] = best; }
                }
            }
            return false;
        }

        public bool ValidEdges()
        {
            if (nodes == null || edges == null) return false;
            foreach (var e in edges)
                if (e.a < 0 || e.b < 0 || e.a >= nodes.Length || e.b >= nodes.Length || e.a == e.b ||
                    e.length <= 0 || Math.Abs(e.length - Vector3.Distance(nodes[e.a].position, nodes[e.b].position)) > .05f) return false;
            return true;
        }
    }

    [Serializable] public struct Vector2d
    {
        public double x, y;
        public Vector2d(double x, double y) { this.x = x; this.y = y; }
    }

    [Serializable] public struct GeoPoint
    {
        public double latitude, longitude;
        public GeoPoint(double latitude, double longitude) { this.latitude = latitude; this.longitude = longitude; }
    }
}
