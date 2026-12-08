using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace ARNav
{
    // All directions are horizontal Unity XZ vectors. +X is east and +Z is north
    // before conversion into the authored floor-plan axes.
    public sealed class AutomaticAlignment
    {
        readonly List<float> yawSamples = new List<float>(30);
        Vector3 startCameraPosition;
        Vector3 firstMapDirection;
        Vector3 mapNorth;
        public bool Ready { get; private set; }
        public float YawDegrees { get; private set; }
        public float Confidence { get; private set; }
        public string Source { get; private set; } = "none";
        public float WallAgreementDegrees { get; private set; } = -1;

        public static Vector3 AuthoredMapNorth(RouteGraph graph)
        {
            var a = graph.rooms[0]; var b = graph.rooms[1]; // ELT 3 to ELT 4 is verified straight.
            var ae = RouteGraph.LocalMetres(a.latitude, a.longitude);
            var be = RouteGraph.LocalMetres(b.latitude, b.longitude);
            var geographic = new Vector3((float)(be.x - ae.x), 0, (float)(be.y - ae.y));
            var authored = graph.nodes[b.node].position - graph.nodes[a.node].position;
            authored.y = 0;
            if (geographic.sqrMagnitude < .01f || authored.sqrMagnitude < .01f) return Vector3.forward;
            return (Quaternion.FromToRotation(geographic, authored) * Vector3.forward).normalized;
        }

        public static Vector3 NorthWorldFromDeviceTop(Vector3 deviceTopWorld, float headingDegrees)
        {
            Vector3 horizontal = Vector3.ProjectOnPlane(deviceTopWorld, Vector3.up).normalized;
            return Quaternion.AngleAxis(-headingDegrees, Vector3.up) * horizontal;
        }

        public static float MapYawFromNorth(Vector3 authoredMapNorth, Vector3 observedWorldNorth)
            => Vector3.SignedAngle(authoredMapNorth, observedWorldNorth, Vector3.up);

        public static bool AgreesWithFacing(Vector3 firstMapDirection, float mapYaw,
            Vector3 capturedCameraForward, float toleranceDegrees = 40f)
        {
            Vector3 route = Quaternion.AngleAxis(mapYaw, Vector3.up) * Vector3.ProjectOnPlane(firstMapDirection, Vector3.up);
            Vector3 facing = Vector3.ProjectOnPlane(capturedCameraForward, Vector3.up);
            return route.sqrMagnitude > .01f && facing.sqrMagnitude > .01f &&
                Vector3.Angle(route, facing) <= toleranceDegrees;
        }

        public void Begin(RouteGraph graph, Vector3 startCamera, Vector3 initialMapDirection)
        {
            startCameraPosition = startCamera;
            firstMapDirection = Vector3.ProjectOnPlane(initialMapDirection, Vector3.up).normalized;
            mapNorth = AuthoredMapNorth(graph);
            yawSamples.Clear(); Ready = false; Confidence = 0; Source = "none"; WallAgreementDegrees = -1;
        }

        public bool Update(Transform camera, ARPlaneManager planes, float headingDegrees, float headingAccuracyDegrees)
        {
            if (Ready || !camera || firstMapDirection.sqrMagnitude < .01f) return Ready;
            Vector3 deviceTop = Vector3.ProjectOnPlane(camera.up, Vector3.up);
            bool compassValid = headingAccuracyDegrees >= 0 && headingAccuracyDegrees <= 25 && deviceTop.magnitude >= .28f;
            bool movementValid = Vector3.ProjectOnPlane(camera.position - startCameraPosition, Vector3.up).magnitude >= 2.2f;
            float candidate = 0, baseConfidence = 0;
            if (compassValid)
            {
                Vector3 northWorld = NorthWorldFromDeviceTop(deviceTop, headingDegrees);
                candidate = MapYawFromNorth(mapNorth, northWorld);
                baseConfidence = Mathf.Clamp01(1f - headingAccuracyDegrees / 35f);
                Source = "compass";
            }
            else if (movementValid)
            {
                Vector3 displacement = Vector3.ProjectOnPlane(camera.position - startCameraPosition, Vector3.up).normalized;
                candidate = Vector3.SignedAngle(firstMapDirection, displacement, Vector3.up);
                baseConfidence = .57f;
                Source = "movement";
            }
            else { Confidence = 0; return false; }

            bool wallFound = TryWallDirection(camera.position, planes, out Vector3 wallDirection);
            bool wallConfirmed = false, movementConfirmed = false;
            WallAgreementDegrees = -1;
            if (wallFound)
            {
                Vector3 expected = Quaternion.AngleAxis(candidate, Vector3.up) * firstMapDirection;
                float direct = Vector3.Angle(expected, wallDirection);
                if (direct > 90f) wallDirection = -wallDirection;
                float difference = Vector3.SignedAngle(expected, wallDirection, Vector3.up);
                WallAgreementDegrees = Mathf.Abs(difference);
                if (Mathf.Abs(difference) <= 25f)
                {
                    wallConfirmed = true;
                    candidate = Mathf.Repeat(candidate + difference * .7f + 180f, 360f) - 180f;
                    baseConfidence = Mathf.Min(1f, baseConfidence + .22f);
                    Source += "+wall";
                }
                // A vertical plane may be a door or furniture, so a disagreement
                // cannot veto an otherwise stable compass estimate.
            }
            if (compassValid && movementValid)
            {
                Vector3 movement = Vector3.ProjectOnPlane(camera.position - startCameraPosition, Vector3.up).normalized;
                float agreement = Vector3.Angle(Quaternion.AngleAxis(candidate, Vector3.up) * firstMapDirection, movement);
                if (agreement > 50f) { Confidence = 0; return false; }
                movementConfirmed = true;
                baseConfidence = Mathf.Min(1f, baseConfidence + .15f);
            }
            if (yawSamples.Count > 0 && Mathf.Abs(Mathf.DeltaAngle(yawSamples[yawSamples.Count - 1], candidate)) > 35f)
                return false; // A sudden magnetic/plane outlier cannot rotate the map.
            yawSamples.Add(candidate);
            if (yawSamples.Count > 24) yawSamples.RemoveAt(0);
            float x = 0, y = 0;
            foreach (float sample in yawSamples) { x += Mathf.Cos(sample * Mathf.Deg2Rad); y += Mathf.Sin(sample * Mathf.Deg2Rad); }
            float mean = Mathf.Atan2(y, x) * Mathf.Rad2Deg;
            float worst = 0;
            foreach (float sample in yawSamples) worst = Mathf.Max(worst, Mathf.Abs(Mathf.DeltaAngle(mean, sample)));
            Confidence = Mathf.Clamp01(baseConfidence + Mathf.Min(.15f, yawSamples.Count * .015f) - worst / 90f);
            bool stableCompass = compassValid && headingAccuracyDegrees <= 15f && worst <= 8f;
            if (yawSamples.Count >= 10 && worst <= 12f && Confidence >= .76f &&
                (stableCompass || wallConfirmed || movementConfirmed))
            { YawDegrees = mean; Ready = true; }
            return Ready;
        }

        static bool TryWallDirection(Vector3 camera, ARPlaneManager planes, out Vector3 tangent)
        {
            tangent = Vector3.zero;
            if (!planes) return false;
            float best = float.PositiveInfinity;
            foreach (var plane in planes.trackables)
            {
                if (plane.alignment != PlaneAlignment.Vertical || plane.trackingState != TrackingState.Tracking || plane.size.x < 1.2f) continue;
                Vector3 horizontal = plane.transform.position - camera; horizontal.y = 0;
                if (horizontal.sqrMagnitude > 16f || horizontal.sqrMagnitude >= best) continue;
                Vector3 normal = Vector3.ProjectOnPlane(plane.transform.up, Vector3.up).normalized;
                if (normal.sqrMagnitude < .5f) continue;
                tangent = Vector3.Cross(Vector3.up, normal).normalized;
                best = horizontal.sqrMagnitude;
            }
            return best < float.PositiveInfinity;
        }
    }
}
