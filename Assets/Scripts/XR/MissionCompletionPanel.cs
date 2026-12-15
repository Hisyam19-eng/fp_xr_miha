using System;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;
using XRFixIt.Gameplay;

namespace XRFixIt.XR
{
    /// <summary>
    /// Displays the post-mission completion choice UI (take another randomized mission or rest)
    /// and a compact desk-side "Ambil Misi Baru" action card when the player chooses to rest first.
    /// Supports both Pico 4 VR tracked-device rays and Desktop mouse clicks.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MissionCompletionPanel : MonoBehaviour
    {
        private const float ModalDistance = 0.94f;
        private const float ModalScale = 0.00118f;
        private const float ModalRise = 0.08f;
        private const float ModalWidth = 504f;
        private const float ModalHeight = 356f;

        private const float DeskCardWidth = 376f;
        private const float DeskCardHeight = 162f;
        private const float DeskCardScale = 0.00056f;

        private static readonly Color PanelColor = new Color32(22, 36, 42, 248);
        private static readonly Color TrackColor = new Color32(46, 66, 74, 255);
        private static readonly Color AccentColor = new Color32(115, 224, 228, 255);
        private static readonly Color TextColor = new Color32(244, 248, 247, 255);
        private static readonly Color MutedTextColor = new Color32(194, 214, 218, 255);

        private static Material overlayUiMaterial;

        private readonly RaycastHit[] surfaceHits = new RaycastHit[16];

        private XROrigin xrOrigin;
        private Camera playerCamera;
        private LaptopDisassemblyManager disassemblyManager;
        private LaptopTopDownInspectController inspectController;

        private RectTransform modalRoot;
        private Canvas modalCanvas;
        private TextMeshProUGUI modalMissionLabel;
        private TextMeshProUGUI modalProgressLabel;
        private TextMeshProUGUI modalHintLabel;

        private RectTransform deskCardRoot;
        private Canvas deskCardCanvas;
        private TextMeshProUGUI deskCardSummaryLabel;

        private Action onTakeNextMission;
        private Action onRestChosen;
        private bool uiBuilt;

        /// <summary>True while the main post-mission choice modal is active.</summary>
        public bool IsModalOpen => modalRoot != null && modalRoot.gameObject.activeSelf;

        /// <summary>True while the compact desk-side "Ambil Misi Baru" card is visible.</summary>
        public bool IsDeskCardVisible => deskCardRoot != null && deskCardRoot.gameObject.activeSelf;

        private void Awake()
        {
            ResolveSceneReferences();
        }

        private void LateUpdate()
        {
            bool paused = PauseMenu.IsOpen;
            if (modalCanvas != null && modalRoot != null && modalRoot.gameObject.activeSelf)
            {
                modalCanvas.enabled = !paused;
            }

            if (deskCardCanvas != null && deskCardRoot != null && deskCardRoot.gameObject.activeSelf)
            {
                deskCardCanvas.enabled = !paused;
                if (!paused)
                {
                    PlaceDeskActionCard();
                }
            }
        }

        private void OnDisable()
        {
            HideAll();
        }

        /// <summary>Shows the post-mission completion modal in front of the player camera.</summary>
        public void ShowChoiceModal(
            RepairMissionDefinition completedMission,
            MissionManager missionManager,
            Action takeNextMissionCallback,
            Action restChosenCallback = null)
        {
            ResolveSceneReferences();
            EnsureInterfaceBuilt();

            onTakeNextMission = takeNextMissionCallback;
            onRestChosen = restChosenCallback;

            UpdateTextContent(completedMission, missionManager);
            PlaceModalInFrontOfCamera();

            if (deskCardRoot != null) deskCardRoot.gameObject.SetActive(false);
            if (modalRoot != null) modalRoot.gameObject.SetActive(true);
            if (modalCanvas != null)
            {
                modalCanvas.worldCamera = playerCamera;
                modalCanvas.enabled = !PauseMenu.IsOpen;
            }
        }

        /// <summary>Dismisses the modal and leaves a compact desk-side button so the player can take a new mission anytime.</summary>
        public void ShowDeskActionCardOnly()
        {
            ResolveSceneReferences();
            EnsureInterfaceBuilt();

            if (modalRoot != null) modalRoot.gameObject.SetActive(false);
            if (deskCardRoot != null)
            {
                deskCardRoot.gameObject.SetActive(true);
                PlaceDeskActionCard();
            }
            if (deskCardCanvas != null)
            {
                deskCardCanvas.worldCamera = playerCamera;
                deskCardCanvas.enabled = !PauseMenu.IsOpen;
            }
        }

        /// <summary>Hides both the modal choice panel and the compact desk card.</summary>
        public void HideAll()
        {
            if (modalRoot != null) modalRoot.gameObject.SetActive(false);
            if (deskCardRoot != null) deskCardRoot.gameObject.SetActive(false);
        }

        private void HandleTakeNextClicked()
        {
            if (PauseMenu.IsOpen) return;
            Action callback = onTakeNextMission;
            HideAll();
            callback?.Invoke();
        }

        private void HandleRestClicked()
        {
            if (PauseMenu.IsOpen) return;
            ShowDeskActionCardOnly();
            onRestChosen?.Invoke();
        }

        private void UpdateTextContent(RepairMissionDefinition completedMission, MissionManager missionManager)
        {
            string missionTitle = completedMission != null && !string.IsNullOrWhiteSpace(completedMission.title)
                ? completedMission.title
                : "Perbaikan Laptop";

            int uniqueDone = missionManager != null ? missionManager.CompletedUniqueMissionsCount : 1;
            int uniqueTotal = missionManager != null ? missionManager.TotalUniqueMissions : 3;
            int totalDone = missionManager != null ? missionManager.TotalCompletedMissionsCount : 1;
            bool allUniqueDone = missionManager != null && missionManager.HasCompletedAllUniqueMissions;

            if (modalMissionLabel != null)
            {
                modalMissionLabel.text = missionTitle;
            }

            if (modalProgressLabel != null)
            {
                string nextRuleText = allUniqueDone
                    ? "Semua kasus sudah dikerjakan! Misi berikutnya diacak ulang tanpa kasus berulang berdekatan."
                    : "Misi berikutnya akan dipilih acak dari kasus yang belum dikerjakan.";

                modalProgressLabel.text =
                    $"Kasus unik selesai: {uniqueDone}/{uniqueTotal}  •  Total misi: {totalDone}\n\n{nextRuleText}";
            }

            if (modalHintLabel != null)
            {
                modalHintLabel.text = DesktopFallbackLocomotion.IsXRDisplayActive()
                    ? "Arahkan controller & tekan Trigger untuk memilih"
                    : "Klik tombol atau tekan N untuk ambil misi baru";
            }

            if (deskCardSummaryLabel != null)
            {
                string statusLine = allUniqueDone
                    ? $"Semua kasus selesai ({uniqueDone}/{uniqueTotal})"
                    : $"Kasus selesai: {uniqueDone}/{uniqueTotal}";
                deskCardSummaryLabel.text = $"<b>Misi Selesai!</b>\n{statusLine} • Total: {totalDone}";
            }
        }

        private void PlaceModalInFrontOfCamera()
        {
            Camera cam = ResolveCamera();
            if (cam == null || modalRoot == null) return;

            Transform view = cam.transform;
            Vector3 flatForward = Vector3.ProjectOnPlane(view.forward, Vector3.up);
            if (flatForward.sqrMagnitude < 0.001f) flatForward = view.forward;
            flatForward.Normalize();

            Vector3 offset = flatForward * ModalDistance + Vector3.up * ModalRise;
            float distance = FindSafePanelDistance(view, offset.normalized, ModalDistance, ModalWidth * ModalScale, ModalHeight * ModalScale);
            Vector3 targetPos = view.position + offset * (distance / ModalDistance);

            modalRoot.SetPositionAndRotation(targetPos, Quaternion.LookRotation(targetPos - view.position, Vector3.up));
            modalRoot.localScale = Vector3.one * (ModalScale * distance / ModalDistance);
        }

        private void PlaceDeskActionCard()
        {
            Camera cam = ResolveCamera();
            if (deskCardRoot == null) return;

            Vector3 targetPos;
            if (disassemblyManager != null)
            {
                Vector3 deskForward = inspectController != null && inspectController.InspectForward.sqrMagnitude > 0.001f
                    ? inspectController.InspectForward
                    : Vector3.ProjectOnPlane(-disassemblyManager.transform.forward, Vector3.up).normalized;
                if (deskForward.sqrMagnitude < 0.001f) deskForward = Vector3.left;
                Vector3 deskLeft = Vector3.Cross(deskForward, Vector3.up).normalized;

                targetPos = disassemblyManager.transform.position
                    + deskForward * 0.24f
                    + deskLeft * 0.56f
                    + Vector3.up * 0.36f;
            }
            else if (cam != null)
            {
                Vector3 flatFwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up).normalized;
                if (flatFwd.sqrMagnitude < 0.001f) flatFwd = Vector3.forward;
                targetPos = cam.transform.position + flatFwd * 1.1f;
            }
            else
            {
                return;
            }

            Vector3 away = cam != null ? targetPos - cam.transform.position : Vector3.forward;
            if (away.sqrMagnitude < 0.001f) away = Vector3.forward;
            deskCardRoot.SetPositionAndRotation(targetPos, Quaternion.LookRotation(away, Vector3.up));
            deskCardRoot.localScale = Vector3.one * DeskCardScale;
        }

        private float FindSafePanelDistance(Transform view, Vector3 direction, float defaultDistance, float worldWidth, float worldHeight)
        {
            float distance = defaultDistance;
            float halfW = worldWidth * 0.52f;
            float halfH = worldHeight * 0.52f;

            Vector3[] cornerOffsets =
            {
                Vector3.zero,
                view.right * halfW + Vector3.up * halfH,
                -view.right * halfW + Vector3.up * halfH,
                view.right * halfW - Vector3.up * halfH,
                -view.right * halfW - Vector3.up * halfH
            };

            for (int c = 0; c < cornerOffsets.Length; c++)
            {
                Vector3 targetPoint = view.position + direction * defaultDistance + cornerOffsets[c];
                Vector3 rayDir = targetPoint - view.position;
                float rayLen = rayDir.magnitude;
                if (rayLen < 0.001f) continue;

                int count = Physics.RaycastNonAlloc(view.position, rayDir / rayLen, surfaceHits, rayLen,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = surfaceHits[i];
                    if (xrOrigin != null && hit.transform.IsChildOf(xrOrigin.transform)) continue;
                    float depth = Vector3.Dot(hit.point - view.position, direction);
                    distance = Mathf.Min(distance, Mathf.Max(0.42f, depth - 0.14f));
                }
            }

            return distance;
        }

        private void EnsureInterfaceBuilt()
        {
            if (uiBuilt) return;
            uiBuilt = true;
            BuildModalCanvas();
            BuildDeskActionCanvas();
        }

        private void BuildModalCanvas()
        {
            var canvasObject = new GameObject(
                "Mission Complete Choice",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(GraphicRaycaster),
                typeof(TrackedDeviceGraphicRaycaster),
                typeof(UnityEngine.UI.Image));

            modalRoot = (RectTransform)canvasObject.transform;
            modalRoot.SetParent(transform, false);
            modalRoot.sizeDelta = new Vector2(ModalWidth, ModalHeight);
            modalRoot.localScale = Vector3.one * ModalScale;

            modalCanvas = canvasObject.GetComponent<Canvas>();
            modalCanvas.renderMode = RenderMode.WorldSpace;
            modalCanvas.worldCamera = ResolveCamera();
            modalCanvas.sortingOrder = 95;

            StyleImage(canvasObject.GetComponent<UnityEngine.UI.Image>(), PanelColor, overlay: true, raycast: true);

            MakeText(modalRoot, "Title", "Misi Selesai!", 30f, 22f, ModalWidth - 60f, 44f, 34f,
                FontStyles.Bold, TextAlignmentOptions.Center, TextColor, overlay: true);

            modalMissionLabel = MakeText(modalRoot, "Completed Mission", "", 30f, 70f, ModalWidth - 60f, 36f, 24f,
                FontStyles.Bold, TextAlignmentOptions.Center, AccentColor, overlay: true);

            modalProgressLabel = MakeText(modalRoot, "Progress", "", 32f, 114f, ModalWidth - 64f, 120f, 20f,
                FontStyles.Normal, TextAlignmentOptions.Top, MutedTextColor, overlay: true);
            modalProgressLabel.textWrappingMode = TextWrappingModes.Normal;

            MakeButton(modalRoot, "Istirahat Dulu", 30f, 250f, 198f, 52f, HandleRestClicked, primary: false, overlay: true);
            MakeButton(modalRoot, "Ambil Misi Lagi", 246f, 250f, 228f, 52f, HandleTakeNextClicked, primary: true, overlay: true);

            modalHintLabel = MakeText(modalRoot, "Hint", "", 30f, 314f, ModalWidth - 60f, 26f, 16f,
                FontStyles.Normal, TextAlignmentOptions.Center, MutedTextColor, overlay: true);

            canvasObject.SetActive(false);
        }

        private void BuildDeskActionCanvas()
        {
            var canvasObject = new GameObject(
                "Next Mission Desk Action",
                typeof(RectTransform),
                typeof(Canvas),
                typeof(GraphicRaycaster),
                typeof(TrackedDeviceGraphicRaycaster),
                typeof(UnityEngine.UI.Image));

            deskCardRoot = (RectTransform)canvasObject.transform;
            deskCardRoot.SetParent(transform, false);
            deskCardRoot.sizeDelta = new Vector2(DeskCardWidth, DeskCardHeight);
            deskCardRoot.localScale = Vector3.one * DeskCardScale;

            deskCardCanvas = canvasObject.GetComponent<Canvas>();
            deskCardCanvas.renderMode = RenderMode.WorldSpace;
            deskCardCanvas.worldCamera = ResolveCamera();
            deskCardCanvas.sortingOrder = 50;

            StyleImage(canvasObject.GetComponent<UnityEngine.UI.Image>(), PanelColor, overlay: false, raycast: true);

            deskCardSummaryLabel = MakeText(deskCardRoot, "Summary", "", 22f, 16f, DeskCardWidth - 44f, 68f, 22f,
                FontStyles.Normal, TextAlignmentOptions.Center, TextColor, overlay: false);
            deskCardSummaryLabel.richText = true;
            deskCardSummaryLabel.textWrappingMode = TextWrappingModes.Normal;

            MakeButton(deskCardRoot, "Ambil Misi Baru", 28f, 94f, DeskCardWidth - 56f, 48f, HandleTakeNextClicked,
                primary: true, overlay: false);

            canvasObject.SetActive(false);
        }

        private void ResolveSceneReferences()
        {
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            if (playerCamera == null) playerCamera = xrOrigin != null && xrOrigin.Camera != null ? xrOrigin.Camera : Camera.main;
            if (disassemblyManager == null) disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            if (inspectController == null) inspectController = FindAnyObjectByType<LaptopTopDownInspectController>();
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

        private static UnityEngine.UI.Button MakeButton(
            RectTransform parent,
            string text,
            float left,
            float top,
            float width,
            float height,
            UnityEngine.Events.UnityAction action,
            bool primary,
            bool overlay)
        {
            RectTransform rect = MakeRect(parent, text, left, top, width, height);
            UnityEngine.UI.Image image = rect.gameObject.AddComponent<UnityEngine.UI.Image>();
            StyleImage(image, primary ? AccentColor : TrackColor, overlay, raycast: true);

            UnityEngine.UI.Button button = rect.gameObject.AddComponent<UnityEngine.UI.Button>();
            button.targetGraphic = image;
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.92f, 0.98f, 1f, 1f);
            colors.pressedColor = new Color(0.78f, 0.88f, 0.92f, 1f);
            colors.selectedColor = colors.highlightedColor;
            button.colors = colors;
            button.onClick.AddListener(action);

            MakeText(rect, "Label", text, 0f, 0f, width, height, 22f,
                FontStyles.Bold, TextAlignmentOptions.Center, primary ? PanelColor : TextColor, overlay);
            return button;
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
            Color color,
            bool overlay)
        {
            var label = MakeRect(parent, name, left, top, width, height).gameObject.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.fontStyle = style;
            label.alignment = alignment;
            label.color = color;
            label.raycastTarget = false;
            if (overlay) ApplyOverlayFontMaterial(label);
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

        private static void StyleImage(UnityEngine.UI.Image image, Color color, bool overlay, bool raycast)
        {
            image.sprite = WorldTextPanel.RoundedSprite;
            image.type = UnityEngine.UI.Image.Type.Sliced;
            image.color = color;
            if (overlay) image.material = GetOverlayUiMaterial();
            image.raycastTarget = raycast;
        }

        private static Material GetOverlayUiMaterial()
        {
            if (overlayUiMaterial != null) return overlayUiMaterial;
            Shader uiShader = Shader.Find("UI/Default");
            if (uiShader == null) return null;
            overlayUiMaterial = new Material(uiShader) { hideFlags = HideFlags.HideAndDontSave };
            overlayUiMaterial.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);
            return overlayUiMaterial;
        }

        private static void ApplyOverlayFontMaterial(TextMeshProUGUI label)
        {
            if (label == null || label.fontSharedMaterial == null) return;
            Shader overlayShader = Shader.Find("TextMeshPro/Distance Field Overlay");
            if (overlayShader == null) return;
            Material mat = new Material(label.fontSharedMaterial) { hideFlags = HideFlags.HideAndDontSave };
            mat.shader = overlayShader;
            label.fontMaterial = mat;
        }
    }
}
