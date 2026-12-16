using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace XRFixIt.AI
{
    /// <summary>
    /// Serializable configuration for OpenRouter STT & LLM requests.
    /// Stored in Assets/StreamingAssets/openrouter_config.json (gitignored).
    /// </summary>
    [Serializable]
    public class OpenRouterConfigData
    {
        public string baseUrl = "https://openrouter.ai/api/v1";
        public string apiKey = "";
        public string sttModel = "google/gemini-2.5-flash";
        public string chatModel = "google/gemini-2.5-flash";
        public string ttsModel = "google/gemini-2.5-flash-tts";
        public string ttsVoice = "Kore";
        public string ttsFormat = "wav";
        public float ttsSpeed = 1.0f;
        public bool enableTts = true;
        public string sttLanguage = "id";
        public string appTitle = "XRFixIt - Miha Assistant";
        public string httpReferer = "https://xrfixit.local";

        public bool HasValidApiKey =>
            !string.IsNullOrWhiteSpace(apiKey) &&
            !apiKey.Contains("PASTE_YOUR", StringComparison.OrdinalIgnoreCase) &&
            !apiKey.Contains("REPLACE", StringComparison.OrdinalIgnoreCase);

        public bool CanMakeRequests => HasValidApiKey;

        public string NormalizedBaseUrl =>
            string.IsNullOrWhiteSpace(baseUrl) ? "https://openrouter.ai/api/v1" : baseUrl.TrimEnd('/');

        public string EffectiveSttModel =>
            string.IsNullOrWhiteSpace(sttModel) ? "google/gemini-2.5-flash" : sttModel.Trim();

        public string EffectiveChatModel =>
            string.IsNullOrWhiteSpace(chatModel) ? "google/gemini-2.5-flash" : chatModel.Trim();

        public string EffectiveTtsModel =>
            string.IsNullOrWhiteSpace(ttsModel) ? "google/gemini-2.5-flash-tts" : ttsModel.Trim();

        public string EffectiveTtsVoice =>
            string.IsNullOrWhiteSpace(ttsVoice) ? "Kore" : ttsVoice.Trim();

        public string EffectiveTtsFormat =>
            string.IsNullOrWhiteSpace(ttsFormat) ? "wav" : ttsFormat.Trim().ToLowerInvariant();

        public float EffectiveTtsSpeed => Mathf.Clamp(ttsSpeed <= 0f ? 1.0f : ttsSpeed, 0.5f, 2.0f);
    }

    /// <summary>
    /// Loads OpenRouter configuration from StreamingAssets/openrouter_config.json (gitignored)
    /// with fallback to the OPENROUTER_API_KEY environment variable.
    /// Works on both Desktop/Editor (non-VR) and Android/Quest/PICO (VR).
    /// </summary>
    public static class OpenRouterConfigLoader
    {
        public const string ConfigFileName = "openrouter_config.json";
        public const string EnvVarName = "OPENROUTER_API_KEY";

        public static IEnumerator LoadAsync(Action<OpenRouterConfigData> onLoaded)
        {
            OpenRouterConfigData config = new OpenRouterConfigData();
            string path = Path.Combine(Application.streamingAssetsPath, ConfigFileName);

            if (path.Contains("://") || path.Contains("jar:"))
            {
                using (UnityWebRequest req = UnityWebRequest.Get(path))
                {
                    yield return req.SendWebRequest();
                    if (req.result == UnityWebRequest.Result.Success && !string.IsNullOrWhiteSpace(req.downloadHandler.text))
                    {
                        ApplyJson(req.downloadHandler.text, config);
                    }
                }
            }
            else if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        ApplyJson(json, config);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[OpenRouterConfig] Gagal membaca {ConfigFileName}: {ex.Message}");
                }
            }

            if (!config.HasValidApiKey)
            {
                string envKey = GetEnvironmentApiKey();
                if (!string.IsNullOrWhiteSpace(envKey))
                {
                    config.apiKey = envKey.Trim();
                }
            }

            if (!config.HasValidApiKey)
            {
                Debug.LogWarning(
                    $"[OpenRouterConfig] API key OpenRouter belum diisi. " +
                    $"Masukkan key Anda di Assets/StreamingAssets/{ConfigFileName} atau environment variable {EnvVarName}.");
            }

            onLoaded?.Invoke(config);
        }

        private static string GetEnvironmentApiKey()
        {
            string key = Environment.GetEnvironmentVariable(EnvVarName);
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            if (string.IsNullOrWhiteSpace(key))
            {
                key = Environment.GetEnvironmentVariable(EnvVarName, EnvironmentVariableTarget.User);
            }
#endif
            return key;
        }

        private static void ApplyJson(string json, OpenRouterConfigData target)
        {
            try
            {
                OpenRouterConfigData parsed = JsonUtility.FromJson<OpenRouterConfigData>(json);
                if (parsed == null) return;

                if (!string.IsNullOrWhiteSpace(parsed.baseUrl)) target.baseUrl = parsed.baseUrl.Trim();
                if (!string.IsNullOrWhiteSpace(parsed.apiKey)) target.apiKey = parsed.apiKey.Trim();
                if (!string.IsNullOrWhiteSpace(parsed.sttModel)) target.sttModel = parsed.sttModel.Trim();
                if (!string.IsNullOrWhiteSpace(parsed.chatModel)) target.chatModel = parsed.chatModel.Trim();
                if (!string.IsNullOrWhiteSpace(parsed.ttsModel)) target.ttsModel = parsed.ttsModel.Trim();
                if (!string.IsNullOrWhiteSpace(parsed.ttsVoice)) target.ttsVoice = parsed.ttsVoice.Trim();
                if (!string.IsNullOrWhiteSpace(parsed.ttsFormat)) target.ttsFormat = parsed.ttsFormat.Trim();
                if (parsed.ttsSpeed > 0f) target.ttsSpeed = parsed.ttsSpeed;
                if (json.IndexOf("\"enableTts\"", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    target.enableTts = parsed.enableTts;
                }
                if (!string.IsNullOrWhiteSpace(parsed.sttLanguage)) target.sttLanguage = parsed.sttLanguage.Trim();
                if (!string.IsNullOrWhiteSpace(parsed.appTitle)) target.appTitle = parsed.appTitle.Trim();
                if (!string.IsNullOrWhiteSpace(parsed.httpReferer)) target.httpReferer = parsed.httpReferer.Trim();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[OpenRouterConfig] Format JSON tidak valid: {ex.Message}");
            }
        }
    }
}
