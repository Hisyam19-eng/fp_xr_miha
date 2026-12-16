using System;
using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Casters;
using UnityEngine.XR.Interaction.Toolkit.UI;
using XRFixIt.Gameplay;

namespace XRFixIt.XR
{
    /// <summary>
    /// Displays a single realistic pinned paper service-order note on the room's corkboard
    /// (<c>Papan_Memo_Gabus</c>) after a repair mission finishes.
    /// Hidden while any mission is active so the player cannot start a new mission prematurely;
    /// if the player wants to rest after completing a mission, they simply leave the note pinned
    /// until they are ready to take it.
    /// Supports VR controller ray/trigger/grip, direct XRSimpleInteractable selection, and Desktop mouse clicks.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MissionBoardController : MonoBehaviour
    {
        private const float PaperWidthMeters = 0.34f;
        private const float PaperHeightMeters = 0.175f;
        private const float CanvasPixelsPerMeter = 1200f;
        private const float PaperForwardOffset = 0.004f;
        private const float HoverLiftMeters = 0.0055f;
        private const float PaperTiltDegrees = -1.6f;

        // Warm natural paper palette tailored to the cozy corkboard & kosan room lighting.
        private static readonly Color PaperColor = new Color32(250, 243, 222, 255);
        private static readonly Color PaperHoverColor = new Color32(255, 250, 234, 255);
        private static readonly Color PaperBorderColor = new Color32(214, 196, 158, 255);
        private static readonly Color ShadowColor = new Color32(38, 24, 14, 72);
        private static readonly Color HeaderInkColor = new Color32(142, 74, 46, 255);
        private static readonly Color TitleInkColor = new Color32(42, 31, 23, 255);
        private static readonly Color BodyInkColor = new Color32(84, 68, 54, 255);
        private static readonly Color DividerColor = new Color32(204, 184, 146, 255);
        private static readonly Color StampIdleColor = new Color32(198, 92, 58, 255);
        private static readonly Color StampHoverColor = new Color32(224, 108, 68, 255);
        private static readonly Color StampTextColor = new Color32(255, 249, 240, 255);
        private static readonly Color PushpinHeadColor = new Color32(196, 46, 40, 255);
        private static readonly Color PushpinMetalColor = new Color32(175, 178, 184, 255);

        private static readonly List<UnityEngine.XR.InputDevice> XrControllers = new List<UnityEngine.XR.InputDevice>();

        [Header("Interaction")]
        [SerializeField] private float vrRayMaxDistance = 4.5f;
        [SerializeField] private float vrTouchDistance = 0.25f;
        [SerializeField] private float desktopClickMaxDistance = 4.5f;
        [SerializeField] private float hapticAmplitude = 0.28f;
        [SerializeField] private float hapticDuration = 0.06f;

        private GameObject noteRoot;
        private Transform noteSurfaceRoot;
        private BoxCollider noteCollider;
        private XRSimpleInteractable noteInteractable;
        private Canvas noteCanvas;
        private UnityEngine.UI.Image paperImage;
        private UnityEngine.UI.Image stampImage;
        private TextMeshProUGUI headerLabel;
        private TextMeshProUGUI badgeLabel;
        private TextMeshProUGUI titleLabel;
        private TextMeshProUGUI summaryLabel;
        private TextMeshProUGUI actionLabel;
        private Material pinHeadMaterial;
        private Material pinNeedleMaterial;

        private XROrigin xrOrigin;
        private Camera playerCamera;
        private NearFarInteractor[] nearFarInteractors;
        private Transform corkboardTransform;
        private Vector3 restingLocalPos;
        private float currentLift;
        private bool isHovered;
        private bool desktopClickStartedOnNote;
        private float desktopDragDistance;
        private bool wasLeftTriggerPressed;
        private bool wasRightTriggerPressed;
        private bool wasLeftGripPressed;
        private bool wasRightGripPressed;
        private bool uiBuilt;

        private RepairMissionDefinition offeredMission;
        private Action onTakeOfferedMission;

        /// <summary>True while a mission order note is pinned and available to take on the corkboard.</summary>
        public bool IsOfferVisible => noteRoot != null && noteRoot.activeSelf && offeredMission != null;

        /// <summary>The randomized mission currently offered on the board, or null if hidden.</summary>
        public RepairMissionDefinition OfferedMission => IsOfferVisible ? offeredMission : null;

        /// <summary>World-space center of the pinned mission note (for Miha guidance marker).</summary>
        public Vector3 OfferWorldCenter
        {
            get
            {
                if (noteCollider != null) return noteCollider.bounds.center;
                if (noteRoot != null) return noteRoot.transform.position;
                if (TryResolveBoardAnchor(out Vector3 anchorPos, out _)) return anchorPos;
                return transform.position;
            }
        }

        private void Awake()
        {
            ResolveSceneReferences();
        }

        private void OnDisable()
        {
            HideOffer();
        }

        private void OnDestroy()
        {
            UnsubscribeInteractable();
            if (noteRoot != null) Destroy(noteRoot);
            if (pinHeadMaterial != null) Destroy(pinHeadMaterial);
            if (pinNeedleMaterial != null) Destroy(pinNeedleMaterial);
        }

        private void Update()
        {
            if (!IsOfferVisible) return;

            if (PauseMenu.IsOpen)
            {
                desktopClickStartedOnNote = false;
                if (noteCanvas != null) noteCanvas.enabled = false;
                return;
            }

            if (noteCanvas != null && !noteCanvas.enabled)
            {
                noteCanvas.enabled = true;
            }

            bool leftTriggerRising = PollXrControllerButton(InputDeviceCharacteristics.Left, true, ref wasLeftTriggerPressed);
            bool rightTriggerRising = PollXrControllerButton(InputDeviceCharacteristics.Right, true, ref wasRightTriggerPressed);
            bool leftGripRising = PollXrControllerButton(InputDeviceCharacteristics.Left, false, ref wasLeftGripPressed);
            bool rightGripRising = PollXrControllerButton(InputDeviceCharacteristics.Right, false, ref wasRightGripPressed);

            bool vrPointing = CheckVrControllerHoverAndClick(
                leftTriggerRising, rightTriggerRising, leftGripRising, rightGripRising, out bool vrClicked);

            bool desktopHovered = false;
            if (!DesktopFallbackLocomotion.IsXRDisplayActive())
            {
                desktopHovered = HandleDesktopHoverAndClick();
            }

            bool xrInteractableHovered = noteInteractable != null && noteInteractable.isHovered;
            SetHoveredVisual(xrInteractableHovered || vrPointing || desktopHovered);

            // Smooth subtle paper lift off the corkboard when hovered.
            float targetLift = isHovered ? HoverLiftMeters : 0f;
            currentLift = Mathf.Lerp(currentLift, targetLift, Time.unscaledDeltaTime * 14f);
            if (noteSurfaceRoot != null)
            {
                noteSurfaceRoot.localPosition = restingLocalPos + Vector3.back * currentLift;
            }

            if (vrClicked)
            {
                TriggerTakeMission();
            }
        }

        /// <summary>
        /// Pins a single randomized mission order note onto the corkboard after the previous mission completes.
        /// </summary>
        public void ShowMissionOffer(
            RepairMissionDefinition mission,
            MissionManager missionManager,
            Action takeMissionCallback)
        {
            if (mission == null)
            {
                HideOffer();
                return;
            }

            ResolveSceneReferences();
            EnsureNoteBuilt();
            if (noteRoot == null) return;

            offeredMission = mission;
            onTakeOfferedMission = takeMissionCallback;
            desktopClickStartedOnNote = false;
            currentLift = 0f;

            PlaceNoteOnCorkboard();
            PopulateNoteText(mission, missionManager);
            SetHoveredVisual(false);

            noteRoot.SetActive(true);
            if (noteCanvas != null)
            {
                noteCanvas.worldCamera = ResolveCamera();
                noteCanvas.enabled = !PauseMenu.IsOpen;
            }
        }

        /// <summary>Removes/hides the mission note from the corkboard (e.g. while a mission is in progress).</summary>
        public void HideOffer()
        {
            offeredMission = null;
            onTakeOfferedMission = null;
            desktopClickStartedOnNote = false;
            isHovered = false;
            currentLift = 0f;
            if (noteRoot != null)
            {
                noteRoot.SetActive(false);
            }
        }

        private void TriggerTakeMission(IXRInteractor interactor = null)
        {
            if (PauseMenu.IsOpen || !IsOfferVisible) return;

            SendHaptic(interactor, hapticAmplitude, hapticDuration);
            Action callback = onTakeOfferedMission;
            HideOffer();
            callback?.Invoke();
        }

        private void PopulateNoteText(RepairMissionDefinition mission, MissionManager missionManager)
        {
            int nextOrderNumber = missionManager != null ? missionManager.TotalCompletedMissionsCount + 1 : 2;
            int uniqueDone = missionManager != null ? missionManager.CompletedUniqueMissionsCount : 0;
            int uniqueTotal = missionManager != null ? missionManager.TotalUniqueMissions : 3;

            if (headerLabel != null)
            {
                headerLabel.text = $"ORDER SERVIS #{nextOrderNumber}";
            }

            if (badgeLabel != null)
            {
                badgeLabel.text = $"Kasus: {uniqueDone}/{uniqueTotal}";
            }

            if (titleLabel != null)
            {
                titleLabel.text = string.IsNullOrWhiteSpace(mission.title) ? "Perbaikan Laptop" : mission.title;
            }

            if (summaryLabel != null)
            {
                summaryLabel.text = GetShortClientNote(mission);
            }

            if (actionLabel != null)
            {
                actionLabel.text = DesktopFallbackLocomotion.IsXRDisplayActive()
                    ? "Ambil Order  (Trigger)"
                    : "Ambil Order  (Klik)";
            }
        }

        private static string GetShortClientNote(RepairMissionDefinition mission)
        {
            switch (mission.missionType)
            {
                case RepairMissionType.ReplaceBattery:
                    return "\"Baterai laptop drop parah, minta tolong diganti baterai baru.\"";
                case RepairMissionType.AddRam:
                    return "\"Laptop lemot untuk multitasking, minta tolong tambah modul RAM.\"";
                case RepairMissionType.ReplaceThermalPaste:
                    return "\"Laptop cepat panas & kipas berisik, perlu ganti pasta termal CPU.\"";
                default:
                    return string.IsNullOrWhiteSpace(mission.description)
                        ? "Ada klien menunggu servis laptop."
                        : mission.description;
            }
        }

        private void EnsureNoteBuilt()
        {
            if (uiBuilt) return;
            uiBuilt = true;

            noteRoot = new GameObject("Papan_Misi_Order_Note");
            noteRoot.transform.SetParent(null, false);

            noteSurfaceRoot = new GameObject("PaperSurface").transform;
            noteSurfaceRoot.SetParent(noteRoot.transform, false);
            restingLocalPos = Vector3.zero;
            noteSurfaceRoot.localPosition = restingLocalPos;

            // Physical BoxCollider + XRSimpleInteractable so both direct pointer hover/select and UI rays work.
            noteCollider = noteRoot.AddComponent<BoxCollider>();
            noteCollider.size = new Vector3(PaperWidthMeters, PaperHeightMeters, 0.016f);
            noteCollider.center = new Vector3(0f, 0f, -0.004f);

            noteInteractable = noteRoot.AddComponent<XRSimpleInteractable>();
            noteInteractable.hoverEntered.AddListener(OnNoteHoverEntered);
            noteInteractable.hoverExited.AddListener(OnNoteHoverExited);
            noteInteractable.selectEntered.AddListener(OnNoteSelectEntered);
            noteInteractable.activated.AddListener(OnNoteActivated);

            BuildPaperCanvas();
            BuildPushpinVisual();

            noteRoot.SetActive(false);
        }

        private void BuildPaperCanvas()
        {
            float pxW = PaperWidthMeters * CanvasPixelsPerMeter;
            float pxH = PaperHeightMeters * CanvasPixelsPerMeter;

            GameObject canvasGo = new GameObject(
                "OrderNoteCanvas",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(GraphicRaycaster),
                typeof(TrackedDeviceGraphicRaycaster));

            RectTransform rootRect = (RectTransform)canvasGo.transform;
            rootRect.SetParent(noteSurfaceRoot, false);
            rootRect.localPosition = Vector3.zero;
            rootRect.localRotation = Quaternion.identity;
            rootRect.sizeDelta = new Vector2(pxW, pxH);
            rootRect.localScale = Vector3.one / CanvasPixelsPerMeter;

            noteCanvas = canvasGo.GetComponent<Canvas>();
            noteCanvas.renderMode = RenderMode.WorldSpace;
            noteCanvas.worldCamera = ResolveCamera();
            noteCanvas.sortingOrder = 20;

            // Subtle drop shadow behind paper for tactile corkboard depth.
            RectTransform shadowRect = MakeRect(rootRect, "PaperShadow", 5f, 7f, pxW, pxH);
            UnityEngine.UI.Image shadowImg = shadowRect.gameObject.AddComponent<UnityEngine.UI.Image>();
            shadowImg.color = ShadowColor;
            shadowImg.raycastTarget = false;

            // Outer kraft paper border.
            RectTransform borderRect = MakeRect(rootRect, "PaperBorder", 0f, 0f, pxW, pxH);
            UnityEngine.UI.Image borderImg = borderRect.gameObject.AddComponent<UnityEngine.UI.Image>();
            borderImg.color = PaperBorderColor;
            borderImg.raycastTarget = false;

            // Inner warm cream note sheet.
            RectTransform sheetRect = MakeRect(rootRect, "PaperSheet", 3f, 3f, pxW - 6f, pxH - 6f);
            paperImage = sheetRect.gameObject.AddComponent<UnityEngine.UI.Image>();
            paperImage.color = PaperColor;
            paperImage.raycastTarget = true;

            // Clicking anywhere on the paper note takes the mission.
            UnityEngine.UI.Button sheetButton = sheetRect.gameObject.AddComponent<UnityEngine.UI.Button>();
            sheetButton.targetGraphic = paperImage;
            ColorBlock sheetColors = sheetButton.colors;
            sheetColors.normalColor = Color.white;
            sheetColors.highlightedColor = Color.white;
            sheetColors.pressedColor = new Color(0.96f, 0.92f, 0.84f, 1f);
            sheetColors.selectedColor = Color.white;
            sheetButton.colors = sheetColors;
            sheetButton.onClick.AddListener(() => TriggerTakeMission());

            // Top header row (leaves center gap at top for the 3D red pushpin).
            headerLabel = MakeText(sheetRect, "Header", "ORDER SERVIS #2", 16f, 14f, 168f, 24f, 14f,
                FontStyles.Bold, TextAlignmentOptions.Left, HeaderInkColor);

            badgeLabel = MakeText(sheetRect, "Badge", "Kasus: 1/3", pxW - 144f, 14f, 122f, 24f, 14f,
                FontStyles.Normal, TextAlignmentOptions.Right, BodyInkColor);

            // Thin ruled notebook divider line.
            RectTransform dividerRect = MakeRect(sheetRect, "Divider", 16f, 42f, pxW - 38f, 2f);
            UnityEngine.UI.Image dividerImg = dividerRect.gameObject.AddComponent<UnityEngine.UI.Image>();
            dividerImg.color = DividerColor;
            dividerImg.raycastTarget = false;

            // Mission title.
            titleLabel = MakeText(sheetRect, "Title", "Ganti Baterai Laptop", 18f, 50f, pxW - 42f, 36f, 24f,
                FontStyles.Bold, TextAlignmentOptions.Left, TitleInkColor);

            // Short client complaint preview.
            summaryLabel = MakeText(sheetRect, "Summary", "", 18f, 88f, pxW - 42f, 54f, 16f,
                FontStyles.Italic, TextAlignmentOptions.TopLeft, BodyInkColor);
            summaryLabel.textWrappingMode = TextWrappingModes.Normal;

            // Tactile bottom stamp tab ("Ambil Order").
            RectTransform stampRect = MakeRect(sheetRect, "TakeOrderStamp", 18f, pxH - 54f, pxW - 42f, 36f);
            stampImage = stampRect.gameObject.AddComponent<UnityEngine.UI.Image>();
            stampImage.sprite = WorldTextPanel.RoundedSprite;
            stampImage.type = UnityEngine.UI.Image.Type.Sliced;
            stampImage.color = StampIdleColor;
            stampImage.raycastTarget = false;

            actionLabel = MakeText(stampRect, "ActionLabel", "Ambil Order", 0f, 0f, pxW - 42f, 36f, 17f,
                FontStyles.Bold, TextAlignmentOptions.Center, StampTextColor);
        }

        private void BuildPushpinVisual()
        {
            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (litShader != null)
            {
                pinHeadMaterial = new Material(litShader) { hideFlags = HideFlags.HideAndDontSave };
                pinHeadMaterial.color = PushpinHeadColor;
                if (pinHeadMaterial.HasProperty("_Smoothness")) pinHeadMaterial.SetFloat("_Smoothness", 0.65f);

                pinNeedleMaterial = new Material(litShader) { hideFlags = HideFlags.HideAndDontSave };
                pinNeedleMaterial.color = PushpinMetalColor;
                if (pinNeedleMaterial.HasProperty("_Metallic")) pinNeedleMaterial.SetFloat("_Metallic", 0.8f);
            }

            // Pin sits at top-center of the paper, protruding outward along -Z (toward the room / player).
            GameObject pinRoot = new GameObject("Pushpin");
            pinRoot.transform.SetParent(noteSurfaceRoot, false);
            pinRoot.transform.localPosition = new Vector3(0f, PaperHeightMeters * 0.5f - 0.011f, 0f);

            GameObject head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            head.name = "Pushpin_Head";
            Destroy(head.GetComponent<Collider>());
            head.transform.SetParent(pinRoot.transform, false);
            head.transform.localPosition = new Vector3(0f, 0f, -0.007f);
            head.transform.localScale = new Vector3(0.012f, 0.012f, 0.008f);
            if (pinHeadMaterial != null) head.GetComponent<Renderer>().sharedMaterial = pinHeadMaterial;

            GameObject neck = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            neck.name = "Pushpin_Neck";
            Destroy(neck.GetComponent<Collider>());
            neck.transform.SetParent(pinRoot.transform, false);
            neck.transform.localPosition = new Vector3(0f, 0f, -0.003f);
            neck.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            neck.transform.localScale = new Vector3(0.0045f, 0.0035f, 0.0045f);
            if (pinNeedleMaterial != null) neck.GetComponent<Renderer>().sharedMaterial = pinNeedleMaterial;
        }

        private void PlaceNoteOnCorkboard()
        {
            if (noteRoot == null) return;
            if (TryResolveBoardAnchor(out Vector3 pos, out Quaternion rot))
            {
                noteRoot.transform.SetPositionAndRotation(pos, rot);
            }
        }

        private bool TryResolveBoardAnchor(out Vector3 worldPos, out Quaternion worldRot)
        {
            if (corkboardTransform == null)
            {
                GameObject cork = GameObject.Find("Papan_Memo_Gabus");
                if (cork != null) corkboardTransform = cork.transform;
            }

            if (corkboardTransform != null)
            {
                Renderer corkRenderer = corkboardTransform.GetComponent<Renderer>();
                if (corkRenderer != null)
                {
                    Bounds b = corkRenderer.bounds;
                    // Place on the clean lower-center cork area right below Memo_Pink / Memo_Cyan / Memo_Kuning.
                    // Corkboard front face is at b.max.x facing +X; Canvas visible front faces -transform.forward.
                    float centerY = b.min.y + PaperHeightMeters * 0.5f + 0.022f;
                    worldPos = new Vector3(b.max.x + PaperForwardOffset, centerY, b.center.z);
                    worldRot = Quaternion.LookRotation(Vector3.left, Vector3.up) * Quaternion.Euler(0f, 0f, PaperTiltDegrees);
                    return true;
                }
            }

            // Fallback in case corkboard name changes in another scene.
            worldPos = new Vector3(-1.606f, 1.318f, -0.050f);
            worldRot = Quaternion.LookRotation(Vector3.left, Vector3.up) * Quaternion.Euler(0f, 0f, PaperTiltDegrees);
            return true;
        }

        private void OnNoteHoverEntered(HoverEnterEventArgs args)
        {
            if (!IsOfferVisible || PauseMenu.IsOpen) return;
            SetHoveredVisual(true);
            SendHaptic(args.interactorObject, hapticAmplitude * 0.35f, 0.025f);
        }

        private void OnNoteHoverExited(HoverExitEventArgs _)
        {
            if (noteInteractable == null || !noteInteractable.isHovered)
            {
                SetHoveredVisual(false);
            }
        }

        private void OnNoteSelectEntered(SelectEnterEventArgs args)
        {
            TriggerTakeMission(args.interactorObject);
        }

        private void OnNoteActivated(ActivateEventArgs args)
        {
            TriggerTakeMission(args.interactorObject);
        }

        private void UnsubscribeInteractable()
        {
            if (noteInteractable == null) return;
            noteInteractable.hoverEntered.RemoveListener(OnNoteHoverEntered);
            noteInteractable.hoverExited.RemoveListener(OnNoteHoverExited);
            noteInteractable.selectEntered.RemoveListener(OnNoteSelectEntered);
            noteInteractable.activated.RemoveListener(OnNoteActivated);
        }

        private bool CheckVrControllerHoverAndClick(
            bool leftTriggerRising,
            bool rightTriggerRising,
            bool leftGripRising,
            bool rightGripRising,
            out bool clicked)
        {
            clicked = false;
            if (noteCollider == null) return false;

            EnsureNearFarInteractors();
            if (nearFarInteractors == null) return false;

            bool anyHovered = false;
            for (int i = 0; i < nearFarInteractors.Length; i++)
            {
                NearFarInteractor nf = nearFarInteractors[i];
                if (nf == null || !nf.isActiveAndEnabled) continue;

                if (!IsInteractorPointingAtOrTouchingNote(nf)) continue;
                anyHovered = true;

                bool pressed =
                    nf.activateInput.ReadWasPerformedThisFrame() ||
                    nf.uiPressInput.ReadWasPerformedThisFrame() ||
                    nf.selectInput.ReadWasPerformedThisFrame() ||
                    IsHandActionRising(nf.handedness, leftTriggerRising, rightTriggerRising, leftGripRising, rightGripRising);

                if (pressed)
                {
                    SendHaptic(nf, hapticAmplitude, hapticDuration);
                    clicked = true;
                    return true;
                }
            }

            return anyHovered;
        }

        private bool IsInteractorPointingAtOrTouchingNote(NearFarInteractor nf)
        {
            Transform origin = nf.transform;
            CurveInteractionCaster farCaster = nf.GetComponent<CurveInteractionCaster>();
            if (farCaster != null && farCaster.castOrigin != null)
            {
                origin = farCaster.castOrigin;
            }

            Vector3 closest = noteCollider.ClosestPoint(origin.position);
            if ((closest - origin.position).sqrMagnitude <= vrTouchDistance * vrTouchDistance)
            {
                return true;
            }

            Ray ray = new Ray(origin.position, origin.forward);
            return Physics.Raycast(ray, out RaycastHit hit, vrRayMaxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                   hit.collider == noteCollider;
        }

        private bool HandleDesktopHoverAndClick()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null || noteCollider == null) return false;

            Vector2 screenPos = mouse.position.ReadValue();
            bool pointerHitsNote = !IsBlockedByOtherUi() && IsDesktopRayHittingNote(screenPos);

            if (mouse.leftButton.wasPressedThisFrame)
            {
                desktopClickStartedOnNote = pointerHitsNote;
                desktopDragDistance = 0f;
            }
            else if (mouse.leftButton.isPressed && desktopClickStartedOnNote)
            {
                desktopDragDistance += mouse.delta.ReadValue().magnitude;
            }
            else if (mouse.leftButton.wasReleasedThisFrame)
            {
                bool wasClick = desktopClickStartedOnNote && desktopDragDistance < 8f;
                desktopClickStartedOnNote = false;
                if (wasClick && pointerHitsNote)
                {
                    TriggerTakeMission();
                }
            }

            return pointerHitsNote;
        }

        private bool IsDesktopRayHittingNote(Vector2 screenPos)
        {
            Camera cam = ResolveCamera();
            if (cam == null || noteCollider == null) return false;

            Ray ray = cam.ScreenPointToRay(screenPos);
            return Physics.Raycast(ray, out RaycastHit hit, desktopClickMaxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                   hit.collider == noteCollider;
        }

        private bool IsBlockedByOtherUi()
        {
            if (EventSystem.current == null || !EventSystem.current.IsPointerOverGameObject()) return false;
            // Allow clicks over our own world-space paper canvas.
            GameObject selected = EventSystem.current.currentSelectedGameObject;
            if (selected != null && noteRoot != null && selected.transform.IsChildOf(noteRoot.transform))
            {
                return false;
            }
            return false;
        }

        private void SetHoveredVisual(bool hovered)
        {
            if (isHovered == hovered) return;
            isHovered = hovered;

            if (paperImage != null)
            {
                paperImage.color = hovered ? PaperHoverColor : PaperColor;
            }
            if (stampImage != null)
            {
                stampImage.color = hovered ? StampHoverColor : StampIdleColor;
            }
        }

        private void ResolveSceneReferences()
        {
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            if (playerCamera == null) playerCamera = xrOrigin != null && xrOrigin.Camera != null ? xrOrigin.Camera : Camera.main;
        }

        private Camera ResolveCamera()
        {
            if (xrOrigin != null && xrOrigin.Camera != null)
            {
                playerCamera = xrOrigin.Camera;
                return playerCamera;
            }
            if (playerCamera == null) playerCamera = Camera.main;
            return playerCamera;
        }

        private void EnsureNearFarInteractors()
        {
            if (nearFarInteractors != null && nearFarInteractors.Length > 0) return;
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            nearFarInteractors = xrOrigin != null
                ? xrOrigin.GetComponentsInChildren<NearFarInteractor>(true)
                : FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include);
        }

        private static bool IsHandActionRising(
            InteractorHandedness handedness,
            bool leftTriggerRising,
            bool rightTriggerRising,
            bool leftGripRising,
            bool rightGripRising)
        {
            if (handedness == InteractorHandedness.Left) return leftTriggerRising || leftGripRising;
            if (handedness == InteractorHandedness.Right) return rightTriggerRising || rightGripRising;
            return leftTriggerRising || rightTriggerRising || leftGripRising || rightGripRising;
        }

        private static bool PollXrControllerButton(
            InputDeviceCharacteristics handMask,
            bool isTrigger,
            ref bool wasPressed)
        {
            XrControllers.Clear();
            InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.Controller | handMask, XrControllers);

            bool pressed = false;
            for (int i = 0; i < XrControllers.Count; i++)
            {
                UnityEngine.XR.InputDevice dev = XrControllers[i];
                if (isTrigger)
                {
                    if ((dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool btn) && btn) ||
                        (dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float val) && val > 0.5f))
                    {
                        pressed = true;
                        break;
                    }
                }
                else
                {
                    if ((dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.gripButton, out bool btn) && btn) ||
                        (dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.grip, out float val) && val > 0.5f))
                    {
                        pressed = true;
                        break;
                    }
                }
            }

            bool risingEdge = pressed && !wasPressed;
            wasPressed = pressed;
            return risingEdge;
        }

        private static void SendHaptic(IXRInteractor interactor, float amplitude, float duration)
        {
            if (interactor is XRBaseInputInteractor inputInteractor)
            {
                inputInteractor.SendHapticImpulse(amplitude, duration);
            }
        }

        private static TextMeshProUGUI MakeText(
            RectTransform parent,
            string name,
            string text,
            float left,
            float top,
            float width,
            float height,
            float fontSize,
            FontStyles style,
            TextAlignmentOptions alignment,
            Color color)
        {
            var label = MakeRect(parent, name, left, top, width, height).gameObject.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.fontStyle = style;
            label.alignment = alignment;
            label.color = color;
            label.raycastTarget = false;
            return label;
        }

        private static RectTransform MakeRect(Transform parent, string name, float left, float top, float width, float height)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(left, -top);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }
    }
}
