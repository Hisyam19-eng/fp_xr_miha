using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Transformers;

namespace XRFixIt.XR
{
    /// <summary>
    /// Prevents VR/Desktop held objects (screwdriver, laptop disassembly parts, and spare parts)
    /// from clipping through the workbench desk surface, room walls, or floor, while keeping
    /// laptop components and cabinet shelves unobstructed for natural interaction.
    /// </summary>
    public static class HeldSurfaceCollisionGuard
    {
        private const float DefaultSkinMargin = 0.0025f;
        private const float FloorWorldY = 0.0f;
        private const int MaxDepenetrationIterations = 3;

        private static readonly Collider[] OverlapBuffer = new Collider[24];

        private static Collider cachedDeskCollider;
        private static float nextDeskSearchTime = -10f;
        private static BoxCollider probeBox;
        private static XROrigin cachedXrOrigin;
        private static Transform cachedLaptopRoot;
        private static Transform cachedCabinetRoot;

        /// <summary>
        /// Resolves a candidate world-space root position for a held object so its rotated bounding volume
        /// stays cleanly above the desk surface, above the floor, and outside static room walls.
        /// </summary>
        public static bool ResolveHeldObjectPosition(
            Transform rootTransform,
            Collider primaryCollider,
            Vector3 candidateRootPos,
            Quaternion candidateRootRot,
            out Vector3 resolvedRootPos,
            float skinMargin = DefaultSkinMargin)
        {
            resolvedRootPos = candidateRootPos;
            if (rootTransform == null) return false;

            ComputeCandidateObb(
                rootTransform,
                primaryCollider,
                candidateRootPos,
                candidateRootRot,
                out Vector3 obbCenter,
                out Quaternion obbRot,
                out Vector3 halfExtents);

            Vector3 initialPos = resolvedRootPos;
            Vector3 centerOffsetFromRoot = obbCenter - candidateRootPos;

            Collider deskCol = ResolveDeskCollider();

            // 1) Clamp cleanly above the desk top whenever the object's horizontal footprint overlaps the desk.
            ClampAboveDeskAndFloor(deskCol, ref resolvedRootPos, ref obbCenter, obbRot, halfExtents, skinMargin);

            // 2) Push out of static room walls / solid barriers (excluding desk, laptop, cabinet shelves, XR rig, dynamic props).
            PushOutOfRoomWalls(rootTransform, deskCol, ref resolvedRootPos, ref obbCenter, obbRot, halfExtents, skinMargin);

            // 3) Re-verify desk/floor top clamp in case wall depenetration shifted the object over the desk.
            obbCenter = resolvedRootPos + centerOffsetFromRoot;
            ClampAboveDeskAndFloor(deskCol, ref resolvedRootPos, ref obbCenter, obbRot, halfExtents, skinMargin);

            return (resolvedRootPos - initialPos).sqrMagnitude > 1e-8f;
        }

        /// <summary>
        /// Ensures a released Rigidbody is not embedded inside the desk surface before gravity resumes.
        /// </summary>
        public static void DepenetrateRigidbodyIfNeeded(Rigidbody rb, Collider primaryCollider, float skinMargin = DefaultSkinMargin)
        {
            if (rb == null) return;

            if (ResolveHeldObjectPosition(rb.transform, primaryCollider, rb.position, rb.rotation, out Vector3 safePos, skinMargin))
            {
                rb.position = safePos;
                rb.transform.position = safePos;
                if (!rb.isKinematic && rb.linearVelocity.y < 0f)
                {
                    Vector3 v = rb.linearVelocity;
                    v.y = 0f;
                    rb.linearVelocity = v;
                }
            }
        }

        /// <summary>Returns the world-space top Y of the workbench desk collider (if found).</summary>
        public static bool TryGetDeskBounds(out Bounds deskBounds)
        {
            Collider deskCol = ResolveDeskCollider();
            if (deskCol != null)
            {
                deskBounds = deskCol.bounds;
                return true;
            }
            deskBounds = default;
            return false;
        }

        private static void ClampAboveDeskAndFloor(
            Collider deskCol,
            ref Vector3 rootPos,
            ref Vector3 obbCenter,
            Quaternion obbRot,
            Vector3 halfExtents,
            float skinMargin)
        {
            ComputeWorldExtents(obbRot, halfExtents, out float extentX, out float extentY, out float extentZ);

            // Clamp above desk surface whenever the rotated footprint overlaps the desk horizontally.
            if (deskCol != null && deskCol.enabled)
            {
                Bounds deskBounds = deskCol.bounds;
                bool overlapsDeskXZ =
                    (obbCenter.x + extentX) > deskBounds.min.x &&
                    (obbCenter.x - extentX) < deskBounds.max.x &&
                    (obbCenter.z + extentZ) > deskBounds.min.z &&
                    (obbCenter.z - extentZ) < deskBounds.max.z;

                if (overlapsDeskXZ)
                {
                    float lowestY = obbCenter.y - extentY;
                    float minAllowedY = deskBounds.max.y + skinMargin;
                    if (lowestY < minAllowedY)
                    {
                        float lift = minAllowedY - lowestY;
                        rootPos.y += lift;
                        obbCenter.y += lift;
                    }
                }
            }

            // Never dip below the room floor.
            float lowestAfterDesk = obbCenter.y - extentY;
            float minFloorY = FloorWorldY + skinMargin;
            if (lowestAfterDesk < minFloorY)
            {
                float lift = minFloorY - lowestAfterDesk;
                rootPos.y += lift;
                obbCenter.y += lift;
            }
        }

        private static void PushOutOfRoomWalls(
            Transform rootTransform,
            Collider deskCol,
            ref Vector3 rootPos,
            ref Vector3 obbCenter,
            Quaternion obbRot,
            Vector3 halfExtents,
            float skinMargin)
        {
            BoxCollider probe = EnsureProbeBox();
            if (probe == null) return;

            Vector3 safeHalf = new Vector3(
                Mathf.Max(0.004f, halfExtents.x),
                Mathf.Max(0.004f, halfExtents.y),
                Mathf.Max(0.004f, halfExtents.z));
            probe.size = safeHalf * 2f;
            probe.center = Vector3.zero;

            RefreshIgnoredRoots();

            for (int iter = 0; iter < MaxDepenetrationIterations; iter++)
            {
                int hitCount = Physics.OverlapBoxNonAlloc(
                    obbCenter,
                    safeHalf,
                    OverlapBuffer,
                    obbRot,
                    Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);

                bool moved = false;
                for (int i = 0; i < hitCount; i++)
                {
                    Collider other = OverlapBuffer[i];
                    if (ShouldIgnoreCollider(other, rootTransform, deskCol)) continue;

                    if (Physics.ComputePenetration(
                        probe, obbCenter, obbRot,
                        other, other.transform.position, other.transform.rotation,
                        out Vector3 pushDir, out float pushDist))
                    {
                        if (pushDist <= 0.0001f) continue;
                        Vector3 correction = pushDir * (pushDist + skinMargin * 0.5f);
                        rootPos += correction;
                        obbCenter += correction;
                        moved = true;
                    }
                }

                if (!moved) break;
            }
        }

        private static bool ShouldIgnoreCollider(Collider other, Transform selfRoot, Collider deskCol)
        {
            if (other == null || other.isTrigger || other == probeBox || other == deskCol) return true;
            if (other.transform == selfRoot || other.transform.IsChildOf(selfRoot)) return true;

            // Ignore dynamic rigidbodies (other tools/props) so held items don't jitter against them here.
            if (other.attachedRigidbody != null) return true;

            // Ignore non-convex MeshColliders because ComputePenetration cannot push out of them reliably.
            if (other is MeshCollider meshCol && !meshCol.convex) return true;

            // Ignore XR rig, laptop disassembly hierarchy, screw tray, and cabinet shelves/doors
            // so grabbing from the cabinet and seating parts onto the laptop stays effortless.
            Transform t = other.transform;
            if (cachedXrOrigin != null && t.IsChildOf(cachedXrOrigin.transform)) return true;
            if (cachedLaptopRoot != null && t.IsChildOf(cachedLaptopRoot)) return true;
            if (cachedCabinetRoot != null && t.IsChildOf(cachedCabinetRoot)) return true;
            if (other.GetComponentInParent<ScrewTrayDish>() != null) return true;
            if (other.GetComponentInParent<LaptopDisassemblyPart>() != null) return true;
            if (other.GetComponentInParent<CabinetDoorController>() != null) return true;
            if (other.GetComponentInParent<ChairSeatController>() != null) return true;

            return false;
        }

        private static void ComputeCandidateObb(
            Transform rootTransform,
            Collider primaryCollider,
            Vector3 candidateRootPos,
            Quaternion candidateRootRot,
            out Vector3 obbCenter,
            out Quaternion obbRot,
            out Vector3 halfExtents)
        {
            Quaternion deltaRot = candidateRootRot * Quaternion.Inverse(rootTransform.rotation);

            if (primaryCollider is BoxCollider box)
            {
                Vector3 currentCenterWorld = box.transform.TransformPoint(box.center);
                Vector3 currentOffsetWorld = currentCenterWorld - rootTransform.position;
                obbCenter = candidateRootPos + (deltaRot * currentOffsetWorld);
                obbRot = deltaRot * box.transform.rotation;

                Vector3 s = box.transform.lossyScale;
                halfExtents = new Vector3(
                    Mathf.Abs(box.size.x * s.x) * 0.5f,
                    Mathf.Abs(box.size.y * s.y) * 0.5f,
                    Mathf.Abs(box.size.z * s.z) * 0.5f);
                return;
            }

            if (primaryCollider != null && primaryCollider.enabled)
            {
                Bounds b = primaryCollider.bounds;
                Vector3 currentOffsetWorld = b.center - rootTransform.position;
                obbCenter = candidateRootPos + (deltaRot * currentOffsetWorld);
                obbRot = candidateRootRot;
                halfExtents = b.extents;
                return;
            }

            // Fallback to renderer bounds if no active collider is provided (e.g. Desktop carry mode).
            Renderer[] renderers = rootTransform.GetComponentsInChildren<Renderer>(false);
            if (renderers != null && renderers.Length > 0)
            {
                Bounds combined = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++)
                {
                    if (renderers[i] != null) combined.Encapsulate(renderers[i].bounds);
                }
                Vector3 currentOffsetWorld = combined.center - rootTransform.position;
                obbCenter = candidateRootPos + (deltaRot * currentOffsetWorld);
                obbRot = Quaternion.identity;
                halfExtents = combined.extents;
                return;
            }

            obbCenter = candidateRootPos;
            obbRot = candidateRootRot;
            halfExtents = new Vector3(0.02f, 0.02f, 0.02f);
        }

        private static void ComputeWorldExtents(Quaternion rot, Vector3 halfExtents, out float extentX, out float extentY, out float extentZ)
        {
            Vector3 axisX = rot * Vector3.right;
            Vector3 axisY = rot * Vector3.up;
            Vector3 axisZ = rot * Vector3.forward;

            extentX = Mathf.Abs(axisX.x) * halfExtents.x + Mathf.Abs(axisY.x) * halfExtents.y + Mathf.Abs(axisZ.x) * halfExtents.z;
            extentY = Mathf.Abs(axisX.y) * halfExtents.x + Mathf.Abs(axisY.y) * halfExtents.y + Mathf.Abs(axisZ.y) * halfExtents.z;
            extentZ = Mathf.Abs(axisX.z) * halfExtents.x + Mathf.Abs(axisY.z) * halfExtents.y + Mathf.Abs(axisZ.z) * halfExtents.z;
        }

        private static Collider ResolveDeskCollider()
        {
            if (cachedDeskCollider != null) return cachedDeskCollider;
            if (Time.unscaledTime < nextDeskSearchTime && Application.isPlaying) return null;
            nextDeskSearchTime = Time.unscaledTime + 1.0f;

            GameObject deskGo = GameObject.Find("Desk_Collider");
            if (deskGo != null)
            {
                cachedDeskCollider = deskGo.GetComponent<Collider>();
                if (cachedDeskCollider != null) return cachedDeskCollider;
            }

            BoxCollider[] boxes = Object.FindObjectsByType<BoxCollider>(FindObjectsInactive.Exclude);
            for (int i = 0; i < boxes.Length; i++)
            {
                BoxCollider b = boxes[i];
                if (b == null || b.isTrigger || b.attachedRigidbody != null) continue;
                string lower = b.name.ToLowerInvariant();
                if (lower.Contains("desk") || lower.Contains("meja") || lower.Contains("workbench"))
                {
                    cachedDeskCollider = b;
                    return cachedDeskCollider;
                }
            }

            return null;
        }

        private static void RefreshIgnoredRoots()
        {
            if (cachedXrOrigin == null) cachedXrOrigin = Object.FindAnyObjectByType<XROrigin>();
            if (cachedLaptopRoot == null)
            {
                LaptopDisassemblyManager mgr = Object.FindAnyObjectByType<LaptopDisassemblyManager>();
                if (mgr != null) cachedLaptopRoot = mgr.transform;
            }
            if (cachedCabinetRoot == null)
            {
                GameObject cabinet = GameObject.Find("Lemari_Interactable");
                if (cabinet != null) cachedCabinetRoot = cabinet.transform;
            }
        }

        private static BoxCollider EnsureProbeBox()
        {
            if (probeBox != null) return probeBox;
            GameObject go = new GameObject("HeldSurfaceGuardProbe")
            {
                hideFlags = HideFlags.HideAndDontSave,
                layer = 2 // Ignore Raycast
            };
            probeBox = go.AddComponent<BoxCollider>();
            probeBox.isTrigger = true;
            return probeBox;
        }
    }

    /// <summary>
    /// XRIT grab transformer that clamps an XRGrabInteractable's target pose above the desk surface
    /// and outside room walls before VelocityTracking computes velocities, eliminating desk clipping.
    /// </summary>
    public sealed class SurfaceClampingGrabTransformer : IXRGrabTransformer
    {
        private readonly Collider primaryCollider;
        private readonly float skinMargin;

        public SurfaceClampingGrabTransformer(Collider primaryCollider, float skinMargin = 0.0025f)
        {
            this.primaryCollider = primaryCollider;
            this.skinMargin = skinMargin;
        }

        /// <summary>
        /// Ensures the default <see cref="XRGeneralGrabTransformer"/> is registered first (so the held object
        /// follows the hand/controller normally), then appends this surface-clamping transformer right after it.
        /// </summary>
        public static SurfaceClampingGrabTransformer AttachTo(
            XRGrabInteractable grabInteractable,
            Collider primaryCollider,
            float skinMargin = 0.0025f)
        {
            if (grabInteractable == null) return null;

            // XRGrabInteractable only auto-adds XRGeneralGrabTransformer if the transformer lists are empty.
            // Ensure XRGeneralGrabTransformer is present at index 0 before appending our clamp transformer.
            if (grabInteractable.singleGrabTransformersCount == 0 || grabInteractable.multipleGrabTransformersCount == 0)
            {
                if (!grabInteractable.TryGetComponent(out XRGeneralGrabTransformer general))
                {
                    general = grabInteractable.gameObject.AddComponent<XRGeneralGrabTransformer>();
                }
                if (grabInteractable.singleGrabTransformersCount == 0)
                {
                    grabInteractable.AddSingleGrabTransformer(general);
                }
                if (grabInteractable.multipleGrabTransformersCount == 0)
                {
                    grabInteractable.AddMultipleGrabTransformer(general);
                }
            }

            var clamp = new SurfaceClampingGrabTransformer(primaryCollider, skinMargin);
            grabInteractable.AddSingleGrabTransformer(clamp);
            grabInteractable.AddMultipleGrabTransformer(clamp);
            return clamp;
        }

        public bool canProcess => true;

        public void OnLink(XRGrabInteractable grabInteractable)
        {
        }

        public void OnGrab(XRGrabInteractable grabInteractable)
        {
        }

        public void OnGrabCountChanged(XRGrabInteractable grabInteractable, Pose targetPose, Vector3 localScale)
        {
        }

        public void Process(
            XRGrabInteractable grabInteractable,
            XRInteractionUpdateOrder.UpdatePhase updatePhase,
            ref Pose targetPose,
            ref Vector3 localScale)
        {
            if (grabInteractable == null || !grabInteractable.isSelected) return;

            if (HeldSurfaceCollisionGuard.ResolveHeldObjectPosition(
                grabInteractable.transform,
                primaryCollider,
                targetPose.position,
                targetPose.rotation,
                out Vector3 safePos,
                skinMargin))
            {
                targetPose.position = safePos;
            }
        }

        public void OnUnlink(XRGrabInteractable grabInteractable)
        {
        }
    }
}
