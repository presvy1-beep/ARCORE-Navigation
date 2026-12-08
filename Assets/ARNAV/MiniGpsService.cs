using System;
using UnityEngine;

namespace ARNav
{
    public struct GpsReading
    {
        public double latitude, longitude, altitude, timestamp;
        public float horizontalAccuracy, verticalAccuracy;
    }

    // The selected door is the absolute origin. ARCore supplies relative motion;
    // GPS can only make small, accuracy-gated diagnostic corrections.
    public sealed class MiniGpsService
    {
        Vector3 startWorld;
        Vector2d startEastNorth, correction;
        Quaternion worldToMap, mapToEastNorth;
        double lastGpsTimestamp;
        public bool HasStart { get; private set; }
        public bool HasRawGps { get; private set; }
        public GeoPoint RawGps { get; private set; }
        public GeoPoint ArDerived { get; private set; }
        public GeoPoint Fused { get; private set; }
        public GeoPoint MapMatched { get; private set; }
        public double Altitude { get; private set; }
        public float HorizontalAccuracy { get; private set; } = float.PositiveInfinity;
        public float VerticalAccuracy { get; private set; } = float.PositiveInfinity;
        public double GpsTimestamp { get; private set; }
        public float DistanceTravelled { get; private set; }
        public string LastGpsDecision { get; private set; } = "unavailable";
        Vector3 lastTrackedWorld;

        public void Begin(GeoRoom room, Vector3 cameraWorld, float mapYaw, Vector3 authoredMapNorth)
        {
            startWorld = lastTrackedWorld = cameraWorld;
            startEastNorth = RouteGraph.LocalMetres(room.latitude, room.longitude);
            worldToMap = Quaternion.AngleAxis(-mapYaw, Vector3.up);
            mapToEastNorth = Quaternion.Inverse(Quaternion.FromToRotation(Vector3.forward, authoredMapNorth));
            correction = new Vector2d(0, 0);
            DistanceTravelled = 0;
            HasStart = true;
            ArDerived = Fused = MapMatched = new GeoPoint(room.latitude, room.longitude);
        }

        public void SetYaw(float mapYaw) => worldToMap = Quaternion.AngleAxis(-mapYaw, Vector3.up);

        public Vector2d WorldDisplacementEastNorth(Vector3 cameraWorld)
        {
            Vector3 delta = cameraWorld - startWorld; delta.y = 0;
            Vector3 eastNorth = mapToEastNorth * (worldToMap * delta);
            return new Vector2d(eastNorth.x, eastNorth.z);
        }

        public void UpdateAr(Vector3 cameraWorld)
        {
            if (!HasStart) return;
            Vector3 step = cameraWorld - lastTrackedWorld; step.y = 0;
            if (step.magnitude < 2f) DistanceTravelled += step.magnitude; // Ignore a tracking relocalization jump.
            lastTrackedWorld = cameraWorld;
            Vector2d delta = WorldDisplacementEastNorth(cameraWorld);
            ArDerived = RouteGraph.FromLocalMetres(startEastNorth.x + delta.x, startEastNorth.y + delta.y);
            Fused = RouteGraph.FromLocalMetres(startEastNorth.x + delta.x + correction.x,
                startEastNorth.y + delta.y + correction.y);
        }

        public void SetMapMatched(Vector3 routeMapPoint, Vector3 startMapPoint)
        {
            if (!HasStart) return;
            Vector3 delta = routeMapPoint - startMapPoint; delta.y = 0;
            Vector3 eastNorth = mapToEastNorth * delta;
            MapMatched = RouteGraph.FromLocalMetres(startEastNorth.x + eastNorth.x,
                startEastNorth.y + eastNorth.z);
        }

        public static bool IsUsableGps(GpsReading reading, double nowSeconds, GeoPoint predicted)
        {
            if (reading.horizontalAccuracy <= 0 || reading.horizontalAccuracy > 20f ||
                reading.timestamp <= 0 || nowSeconds - reading.timestamp < -2 || nowSeconds - reading.timestamp > 10 ||
                double.IsNaN(reading.latitude) || double.IsNaN(reading.longitude)) return false;
            double error = RouteGraph.HaversineMetres(predicted.latitude, predicted.longitude, reading.latitude, reading.longitude);
            return error <= Math.Max(8d, reading.horizontalAccuracy * 1.5d);
        }

        public void IngestGps(GpsReading reading, double nowSeconds)
        {
            if (reading.timestamp <= lastGpsTimestamp) return;
            lastGpsTimestamp = reading.timestamp;
            RawGps = new GeoPoint(reading.latitude, reading.longitude);
            HasRawGps = true;
            Altitude = reading.altitude;
            HorizontalAccuracy = reading.horizontalAccuracy;
            VerticalAccuracy = reading.verticalAccuracy;
            GpsTimestamp = reading.timestamp;
            if (!HasStart || !IsUsableGps(reading, nowSeconds, Fused))
            { LastGpsDecision = "rejected: stale, inaccurate or inconsistent"; return; }
            Vector2d fix = RouteGraph.LocalMetres(reading.latitude, reading.longitude);
            Vector2d prediction = RouteGraph.LocalMetres(Fused.latitude, Fused.longitude);
            correction.x += Math.Max(-1d, Math.Min(1d, (fix.x - prediction.x) * .1d));
            correction.y += Math.Max(-1d, Math.Min(1d, (fix.y - prediction.y) * .1d));
            correction.x = Math.Max(-5d, Math.Min(5d, correction.x));
            correction.y = Math.Max(-5d, Math.Min(5d, correction.y));
            LastGpsDecision = "small correction accepted";
        }
    }
}
