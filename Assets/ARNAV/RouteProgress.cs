using System.Collections.Generic;
using UnityEngine;

namespace ARNav
{
    public static class RouteProgress
    {
        // The previous segment breaks ties at bends and nearby parallel corridors.
        // Every tracked displacement is considered; there is no per-frame dead zone.
        public static float Match(IReadOnlyList<Vector3> points, IReadOnlyList<float> cumulative,
            Vector3 position, float previous, int previousSegment, out float lateralDistance, out int segment)
        {
            float bestScore = float.PositiveInfinity, along = previous;
            lateralDistance = float.PositiveInfinity;
            segment = Mathf.Clamp(previousSegment, 1, Mathf.Max(1, points.Count - 1));
            position.y = 0;
            for (int i = 1; i < points.Count; i++)
            {
                Vector3 a = points[i - 1], b = points[i]; a.y = b.y = 0;
                Vector3 ab = b - a;
                float t = Mathf.Clamp01(Vector3.Dot(position - a, ab) / Mathf.Max(ab.sqrMagnitude, .0001f));
                float candidate = Mathf.Lerp(cumulative[i - 1], cumulative[i], t);
                float d = Vector3.Distance(position, Vector3.Lerp(a, b, t));
                float score = d + (previous > 0 ? .06f * Mathf.Abs(candidate - previous) : 0f) +
                    .2f * Mathf.Max(0, Mathf.Abs(i - previousSegment) - 1);
                if (score < bestScore) { bestScore = score; along = candidate; lateralDistance = d; segment = i; }
            }
            return along;
        }

        public static float Project(IReadOnlyList<Vector3> points, IReadOnlyList<float> cumulative,
            Vector3 position, float previous, out float lateralDistance, out int segment)
            => Match(points, cumulative, position, previous, 1, out lateralDistance, out segment);

        public static float DeviationSeconds(float previousSeconds, float crossTrack, float tolerance, float deltaSeconds)
            => crossTrack > tolerance ? previousSeconds + deltaSeconds :
                Mathf.Max(0f, previousSeconds - deltaSeconds * 2f);

        public static bool ShouldArrive(float remaining, float lateralDistance, float destinationDistance,
            float dwellSeconds, float arrivalRadius)
            => remaining <= arrivalRadius && lateralDistance < .8f && destinationDistance <= arrivalRadius && dwellSeconds >= 2f;
    }
}
