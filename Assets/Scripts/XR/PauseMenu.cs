using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.UI;
using XRFixIt.AI;
using XRFixIt.Audio;
using XRFixIt.Story;

namespace XRFixIt.XR
{
    [DisallowMultipleComponent]
    public sealed class PauseMenu : MonoBehaviour
    {
        private const string MusicPreference = "XRFixIt.MusicVolume";
        private const string VoicePreference = "XRFixIt.VoiceVolume";
        private const float MenuDistance = 0.92f;
        private const float MenuScale = 0.00122f;
        private const float MenuRise = 0.10f;
        private const float PanelWidth = 464f;
        private const float PanelHeight = 364f;
        private static readonly Color PanelColor = new Color32(22, 36, 42, 255);
        private static readonly Color TrackColor = new Color32(46, 66, 74, 255);
        private static readonly Color AccentColor = new Color32(115, 224, 228, 255);
        private static readonly Color TextColor = new Color32(244, 248, 247, 255);
        private static PauseMenu activeMenu;
        private static Material overlayUiMaterial;

        private readonly List<UnityEngine.XR.InputDevice> rightControllers =
            new List<UnityEngine.XR.InputDevice>();
        private readonly List<LocomotionProvider> suspendedLocomotion = new List<LocomotionProvider>();
        private readonly RaycastHit[] menuSurfaceHits = new RaycastHit[16];
        private XROrigin xrOrigin;
        private Camera playerCamera;
        private BacksoundManager backsound;
        private DialogueManager dialogue;
        private MihaAssistantController miha;
        private StorySequenceController story;
        private RectTransform panel;
        private RectTransform settingsPage;
        private RectTransform quitPage;
        private RectTransform nextMissionButtonRect;
        private RectTransform quitButtonRect;
        private RectTransform resumeButtonRect;
        private RectTransform closeKeyRect;
        private bool rightButtonWasPressed;
        private bool audioWasPaused;
        private float previousTimeScale;
        private float musicVolume;
        private float voiceVolume;

        public static bool IsOpen => activeMenu != null;

        private void Start()
        {
            xrOrigin = FindAnyObjectByType<XROrigin>();
            playerCamera = xrOrigin != null ? xrOrigin.Camera : Camera.main;
            backsound = FindAnyObjectByType<BacksoundManager>();
            dialogue = FindAnyObjectByType<DialogueManager>();
            miha = FindAnyObjectByType<MihaAssistantController>();
            story = FindAnyObjectByType<StorySequenceController>();
            SetMusicVolume(PlayerPrefs.GetFloat(MusicPreference, backsound != null ? backsound.MusicVolume : 0.35f));
            SetVoiceVolume(PlayerPrefs.GetFloat(VoicePreference, 1f));
            BuildInterface();
        }

        private void Update()
        {
            bool rightButtonPressed = IsRightButtonPressed();
            bool escapePressed = Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
            if (escapePressed || (rightButtonPressed && !rightButtonWasPressed))
            {
                if (activeMenu == this)
                {
                    if (quitPage.gameObject.activeSelf) ShowSettings();
                    else Resume();
                }
                else
                {
                    Open();
                }
            }

            rightButtonWasPressed = rightButtonPressed;
        }

        private void OnDisable() => Resume();

        public void Open()
        {
            if (IsOpen || playerCamera == null || panel == null) return;

            Transform view = playerCamera.transform;
            Vector3 offset = view.forward * MenuDistance + view.up * MenuRise;
            float distance = FindMenuDistance(view, offset.normalized);
            panel.SetPositionAndRotation(view.position + offset * (distance / MenuDistance),
                Quaternion.LookRotation(view.forward, view.up));
            panel.localScale = Vector3.one * (MenuScale * distance / MenuDistance);
            ShowSettings();
            panel.gameObject.SetActive(true);

            activeMenu = this;
            previousTimeScale = Time.timeScale;
            audioWasPaused = AudioListener.pause;
            Time.timeScale = 0f;
            AudioListener.pause = true;

            if (xrOrigin == null) return;
            foreach (LocomotionProvider provider in xrOrigin.GetComponentsInChildren<LocomotionProvider>())
            {
                if (!provider.enabled) continue;
                suspendedLocomotion.Add(provider);
                provider.enabled = false;
            }
        }

        private float FindMenuDistance(Transform view, Vector3 direction)
        {
            float distance = MenuDistance;
            float halfW = PanelWidth * MenuScale * 0.55f;
            float halfH = PanelHeight * MenuScale * 0.55f;

            // Cast toward the center and all four panel corners so angled walls/corkboards never clip the edges.
            Vector3[] cornerOffsets =
            {
                Vector3.zero,
                view.right * halfW + view.up * halfH,
                -view.right * halfW + view.up * halfH,
                view.right * halfW - view.up * halfH,
                -view.right * halfW - view.up * halfH
            };

            for (int c = 0; c < cornerOffsets.Length; c++)
            {
                Vector3 targetPoint = view.position + direction * MenuDistance + cornerOffsets[c];
                Vector3 rayDir = targetPoint - view.position;
                float rayLen = rayDir.magnitude;
                if (rayLen < 0.001f) continue;

                int count = Physics.RaycastNonAlloc(view.position, rayDir / rayLen, menuSurfaceHits, rayLen,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = menuSurfaceHits[i];
                    if (xrOrigin != null && hit.transform.IsChildOf(xrOrigin.transform)) continue;
                    float depth = Vector3.Dot(hit.point - view.position, view.forward);
                    distance = Mathf.Min(distance, Mathf.Max(0.36f, depth - 0.14f));
                }
            }

            return distance;
        }

        public void Resume()
        {
            if (activeMenu != this) return;
            if (panel != null) panel.gameObject.SetActive(false);
            activeMenu = null;
            Time.timeScale = previousTimeScale;
            AudioListener.pause = audioWasPaused;
            foreach (LocomotionProvider provider in suspendedLocomotion)
                if (provider != null) provider.enabled = true;
            suspendedLocomotion.Clear();
            PlayerPrefs.Save();
        }

        private bool IsRightButtonPressed()
        {
            rightControllers.Clear();
            InputDevices.GetDevicesWithCharacteristics(
                InputDeviceCharacteristics.Controller | InputDeviceCharacteristics.Right, rightControllers);
            foreach (UnityEngine.XR.InputDevice device in rightControllers)
                if (device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out bool pressed) && pressed)
                    return true;
            return false;
        }

        private void SetMusicVolume(float value)
        {
            musicVolume = Mathf.Clamp01(value);
            if (backsound != null) backsound.SetMusicVolume(musicVolume);
            PlayerPrefs.SetFloat(MusicPreference, musicVolume);
        }

        private void SetVoiceVolume(float value)
        {
            voiceVolume = Mathf.Clamp01(value);
            if (dialogue != null) dialogue.SetVoiceVolume(voiceVolume);
            if (miha != null) miha.SetVoiceVolume(voiceVolume);
            PlayerPrefs.SetFloat(VoicePreference, voiceVolume);
        }

        private void BuildInterface()
        {
            const float panelWidth = PanelWidth;
            const float panelHeight = PanelHeight;
            var canvasObject = new GameObject("Pause Settings", typeof(RectTransform), typeof(Canvas),
                typeof(GraphicRaycaster), typeof(TrackedDeviceGraphicRaycaster), typeof(Image));
            panel = (RectTransform)canvasObject.transform;
            panel.SetParent(transform, false);
            panel.sizeDelta = new Vector2(panelWidth, panelHeight);
            panel.localScale = Vector3.one * MenuScale;
            Canvas canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = playerCamera;
            canvas.sortingOrder = 100;
            StyleImage(canvasObject.GetComponent<Image>(), PanelColor);

            settingsPage = MakeRect(panel, "Settings", 0f, 0f, panelWidth, panelHeight);
            MakeText(settingsPage, "Title", "Jeda", 30f, 19f, 404f, 51f, 37f, FontStyles.Bold);
            MakeSlider(settingsPage, "Musik", 86f, musicVolume, SetMusicVolume);
            MakeSlider(settingsPage, "Suara dialog dan Miha", 168f, voiceVolume, SetVoiceVolume);
            nextMissionButtonRect = MakeButton(settingsPage, "Ambil Misi Baru", 30f, 258f, 404f, TakeNextMission, primary: true);
            quitButtonRect = MakeButton(settingsPage, "Keluar", 30f, 272f, 140f, ShowQuitConfirmation);
            resumeButtonRect = MakeButton(settingsPage, "Lanjut", 192f, 272f, 242f, Resume, primary: true);
            closeKeyRect = MakeText(settingsPage, "Close key", "B (Pico) / Esc (Desktop) untuk menutup",
                30f, 326f, 404f, 24f, 17f, FontStyles.Normal, TextAlignmentOptions.Center).rectTransform;
            nextMissionButtonRect.gameObject.SetActive(false);

            quitPage = MakeRect(panel, "Quit confirmation", 0f, 0f, panelWidth, panelHeight);
            MakeText(quitPage, "Title", "Keluar dari XR-FixIt?", 30f, 38f, 404f, 66f, 31f, FontStyles.Bold);
            MakeText(quitPage, "Message", "Progres dalam sesi ini akan hilang.", 30f, 114f, 404f, 65f, 23f);
            MakeButton(quitPage, "Batal", 30f, 272f, 178f, ShowSettings);
            MakeButton(quitPage, "Keluar", 226f, 272f, 208f, Quit, primary: true);
            quitPage.gameObject.SetActive(false);
            canvasObject.SetActive(false);
        }

        private void ShowSettings()
        {
            if (story == null) story = FindAnyObjectByType<StorySequenceController>();
            bool canTakeNext = story != null && story.CanTakeNextMission;
            float height = canTakeNext ? PanelHeight + 56f : PanelHeight;

            if (panel != null) panel.sizeDelta = new Vector2(PanelWidth, height);
            if (settingsPage != null) settingsPage.sizeDelta = new Vector2(PanelWidth, height);
            if (nextMissionButtonRect != null) nextMissionButtonRect.gameObject.SetActive(canTakeNext);
            if (quitButtonRect != null) quitButtonRect.anchoredPosition = new Vector2(30f, canTakeNext ? -322f : -272f);
            if (resumeButtonRect != null) resumeButtonRect.anchoredPosition = new Vector2(192f, canTakeNext ? -322f : -272f);
            if (closeKeyRect != null) closeKeyRect.anchoredPosition = new Vector2(30f, canTakeNext ? -378f : -326f);

            quitPage.gameObject.SetActive(false);
            settingsPage.gameObject.SetActive(true);
        }

        private void ShowQuitConfirmation()
        {
            if (panel != null) panel.sizeDelta = new Vector2(PanelWidth, PanelHeight);
            settingsPage.gameObject.SetActive(false);
            quitPage.gameObject.SetActive(true);
        }

        private void TakeNextMission()
        {
            if (story == null) story = FindAnyObjectByType<StorySequenceController>();
            Resume();
            story?.RequestNextMission();
        }

        private void Quit()
        {
            Resume();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private static void MakeSlider(RectTransform parent, string title, float top, float value,
            UnityEngine.Events.UnityAction<float> onChanged)
        {
            MakeText(parent, title, title, 30f, top, 335f, 29f, 23f, FontStyles.Bold);
            TextMeshProUGUI percentage = MakeText(parent, title + " value", "", 362f, top, 72f, 29f, 21f,
                FontStyles.Normal, TextAlignmentOptions.MidlineRight);
            RectTransform area = MakeRect(parent, title + " slider", 30f, top + 32f, 404f, 38f);
            area.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.01f);
            Image track = MakeRect(area, "Track", 10f, 14f, 384f, 10f).gameObject.AddComponent<Image>();
            StyleImage(track, TrackColor, false);
            track.rectTransform.pivot = new Vector2(0f, 0.5f);
            track.rectTransform.anchoredPosition = new Vector2(10f, -19f);

            RectTransform fill = MakeRect(track.rectTransform, "Fill", 0f, 0f, 384f, 10f);
            fill.anchorMax = Vector2.one;
            fill.anchorMin = Vector2.zero;
            fill.offsetMin = fill.offsetMax = Vector2.zero;
            Image fillImage = fill.gameObject.AddComponent<Image>();
            fillImage.color = AccentColor;
            fillImage.material = GetOverlayUiMaterial();
            fillImage.raycastTarget = false;

            RectTransform handles = MakeRect(area, "Handle track", 10f, 0f, 384f, 38f);
            RectTransform handle = MakeRect(handles, "Handle", 0f, 0f, 24f, 24f);
            handle.anchorMin = handle.anchorMax = new Vector2(0f, 0.5f);
            handle.pivot = new Vector2(0.5f, 0.5f);
            handle.anchoredPosition = Vector2.zero;
            Image handleImage = handle.gameObject.AddComponent<Image>();
            StyleImage(handleImage, TextColor, false);

            Slider slider = area.gameObject.AddComponent<Slider>();
            slider.fillRect = fill;
            slider.handleRect = handle;
            slider.targetGraphic = handleImage;
            slider.SetValueWithoutNotify(value);
            percentage.text = $"{Mathf.RoundToInt(value * 100f)}%";
            slider.onValueChanged.AddListener(level =>
            {
                percentage.text = $"{Mathf.RoundToInt(level * 100f)}%";
                onChanged(level);
            });
        }

        private static RectTransform MakeButton(RectTransform parent, string text, float left, float top, float width,
            UnityEngine.Events.UnityAction action, bool primary = false)
        {
            RectTransform rect = MakeRect(parent, text, left, top, width, 49f);
            Image image = rect.gameObject.AddComponent<Image>();
            StyleImage(image, primary ? AccentColor : TrackColor);
            Button button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(action);
            TextMeshProUGUI label = MakeText(rect, "Label", text, 0f, 0f, width, 49f, 23f,
                FontStyles.Bold, TextAlignmentOptions.Center);
            if (primary) label.color = PanelColor;
            return rect;
        }

        private static TextMeshProUGUI MakeText(RectTransform parent, string name, string text, float left,
            float top, float width, float height, float fontSize, FontStyles style = FontStyles.Normal,
            TextAlignmentOptions alignment = TextAlignmentOptions.MidlineLeft)
        {
            var label = MakeRect(parent, name, left, top, width, height).gameObject.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.fontStyle = style;
            label.alignment = alignment;
            label.color = TextColor;
            label.raycastTarget = false;
            ApplyOverlayFontMaterial(label);
            return label;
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

        private static RectTransform MakeRect(Transform parent, string name, float left, float top, float width, float height)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(left, -top);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }

        private static void StyleImage(Image image, Color color, bool raycast = true)
        {
            image.sprite = WorldTextPanel.RoundedSprite;
            image.type = Image.Type.Sliced;
            image.color = color;
            image.material = GetOverlayUiMaterial();
            image.raycastTarget = raycast;
        }
    }
}
