using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace ARNav
{
    public sealed class FloorEstimator
    {
        public static bool PlausibleFloor(float areaSquareMetres, float belowCameraMetres, float lateralMetres)
            => areaSquareMetres >= 1.2f && belowCameraMetres >= .9f && belowCameraMetres <= 2.3f && lateralMetres <= 3.5f;

        readonly List<ARRaycastHit> hits = new List<ARRaycastHit>(8);
        float candidateY;
        int consistentSamples;
        float lastRaycast;
        public bool Ready { get; private set; }
        public bool IsProvisional { get; private set; }
        public float Height { get; private set; }
        public float Confidence { get; private set; }
        public int HorizontalCount { get; private set; }
        public int VerticalCount { get; private set; }

        public static float ProvisionalHeight(float initialCameraY, float assumedPhoneHeight)
            => initialCameraY - Mathf.Max(.5f, assumedPhoneHeight);

        public static float RefineHeight(float currentY, float measuredY, float deltaSeconds)
            => Mathf.MoveTowards(currentY, measuredY, Mathf.Max(0f, deltaSeconds) * .12f);

        public void BeginAtCamera(float initialCameraY, float assumedPhoneHeight)
        {
            if (Ready && !IsProvisional) return;
            Height = ProvisionalHeight(initialCameraY, assumedPhoneHeight);
            Ready = true;
            IsProvisional = true;
            Confidence = 0f;
        }

        public void Update(Camera camera, ARPlaneManager planes, ARRaycastManager raycasts)
        {
            if (!camera || !planes) return;
            float lowest = float.PositiveInfinity;
            HorizontalCount = VerticalCount = 0;
            foreach (var plane in planes.trackables)
            {
                if (plane.trackingState != TrackingState.Tracking || plane.subsumedBy) continue;
                if (plane.alignment == PlaneAlignment.Vertical) { VerticalCount++; continue; }
                if (plane.alignment != PlaneAlignment.HorizontalUp) continue;
                HorizontalCount++;
                if (Ready && !IsProvisional) continue;
                float belowCamera = camera.transform.position.y - plane.transform.position.y;
                Vector3 lateral = camera.transform.position - plane.transform.position; lateral.y = 0;
                if (!PlausibleFloor(plane.size.x * plane.size.y, belowCamera, lateral.magnitude)) continue;
                lowest = Mathf.Min(lowest, plane.transform.position.y);
            }
            if (Ready && !IsProvisional) return; // Preserve a world-space floor after AR plane merging.
            if (lowest == float.PositiveInfinity) { consistentSamples = 0; return; }
            if (consistentSamples == 0 || Mathf.Abs(lowest - candidateY) > .06f)
            { candidateY = lowest; consistentSamples = 1; }
            else { candidateY = Mathf.Lerp(candidateY, lowest, .15f); consistentSamples++; }
            bool rayAgreement = false;
            if (raycasts && Time.unscaledTime - lastRaycast > .4f)
            {
                lastRaycast = Time.unscaledTime;
                if (raycasts.Raycast(new Ray(camera.transform.position, Vector3.down), hits, TrackableType.PlaneWithinPolygon))
                    foreach (var hit in hits) if (Mathf.Abs(hit.pose.position.y - candidateY) < .12f) { rayAgreement = true; break; }
            }
            Confidence = Mathf.Clamp01(consistentSamples / 20f + (rayAgreement ? .15f : 0));
            if (consistentSamples >= 20 && Confidence >= .85f)
            {
                if (!Ready) { Height = candidateY; Ready = true; IsProvisional = false; Confidence = 1f; }
                else
                {
                    // A later plane refines the fixed AR-world estimate gradually; phone motion does not.
                    Height = RefineHeight(Height, candidateY, Time.deltaTime);
                    if (Mathf.Abs(Height - candidateY) < .015f)
                    { Height = candidateY; IsProvisional = false; Confidence = 1f; }
                }
            }
        }
    }
}
