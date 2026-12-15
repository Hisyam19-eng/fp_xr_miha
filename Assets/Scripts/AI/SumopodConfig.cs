using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace XRFixIt.AI
{
    /// <summary>Serializable configuration for the OpenAI-compatible Sumopod API.</summary>
    [Serializable]
    public class SumopodConfigData
    {
        public string baseUrl = "https://ai.sumopod.com/v1";
        public string apiKey = "";
        public string chatModel = "gpt-4o-mini";
        public string sttModel = "whisper-1";
        public string ttsModel = "tts-1";
        public string ttsVoice = "nova";
        public string sttLanguage = "id";

        [NonSerialized] public bool UsesDeepSeek;
        [NonSerialized] public bool UsesBackend;

        public bool CanMakeRequests => UsesBackend || HasValidApiKey;

        public bool HasValidApiKey =>
            !string.IsNullOrWhiteSpace(apiKey) &&
            !apiKey.StartsWith("sk-REPLACE", StringComparison.OrdinalIgnoreCase);

        public string NormalizedBaseUrl =>
            string.IsNullOrWhiteSpace(baseUrl) ? "https://ai.sumopod.com/v1" : baseUrl.TrimEnd('/');
    }

    /// <summary>
    /// Loads Sumopod configuration from StreamingAssets/sumopod_config.json (gitignored)
    /// with fallback to the SUMOPOD_API_KEY environment variable.
    /// </summary>
    public static class SumopodConfigLoader
    {
        private const string ConfigFileName = "sumopod_config.json";
        private const string EnvVarName = "SUMOPOD_API_KEY";

        public static IEnumerator LoadAsync(Action<SumopodConfigData> onLoaded, string backendUrl = null)
        {
            if (Uri.TryCreate(backendUrl, UriKind.Absolute, out Uri backend) &&
                backend.Scheme == Uri.UriSchemeHttps)
            {
                onLoaded?.Invoke(CreateDeepSeekConfig(backend.AbsoluteUri, "", true));
                yield break;
            }

#if UNITY_EDITOR || UNITY_STANDALONE
            const string deepSeekVariable = "DEEPSEEK_API_KEY";
            string deepSeekKey = Environment.GetEnvironmentVariable(deepSeekVariable);
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            if (string.IsNullOrWhiteSpace(deepSeekKey))
                deepSeekKey = Environment.GetEnvironmentVariable(deepSeekVariable, EnvironmentVariableTarget.User);
#endif
            if (!string.IsNullOrWhiteSpace(deepSeekKey))
            {
                onLoaded?.Invoke(CreateDeepSeekConfig("https://api.deepseek.com/v1", deepSeekKey.Trim(), false));
                yield break;
            }
#endif

            SumopodConfigData config = new SumopodConfigData();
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
                string json = File.ReadAllText(path);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    ApplyJson(json, config);
                }
            }

            if (!config.HasValidApiKey)
            {
                string envKey = Environment.GetEnvironmentVariable(EnvVarName);
                if (!string.IsNullOrWhiteSpace(envKey))
                {
                    config.apiKey = envKey.Trim();
                }
            }

            onLoaded?.Invoke(config);
        }

        private static SumopodConfigData CreateDeepSeekConfig(string baseUrl, string key, bool usesBackend)
        {
            return new SumopodConfigData
            {
                baseUrl = baseUrl,
                apiKey = key,
                chatModel = "deepseek-flash",
                ttsVoice = "stella",
                UsesDeepSeek = true,
                UsesBackend = usesBackend
            };
        }

        private static void ApplyJson(string json, SumopodConfigData target)
        {
            SumopodConfigData parsed = JsonUtility.FromJson<SumopodConfigData>(json);
            if (parsed == null) return;

            if (!string.IsNullOrWhiteSpace(parsed.baseUrl)) target.baseUrl = parsed.baseUrl;
            if (!string.IsNullOrWhiteSpace(parsed.apiKey)) target.apiKey = parsed.apiKey;
            if (!string.IsNullOrWhiteSpace(parsed.chatModel)) target.chatModel = parsed.chatModel;
            if (!string.IsNullOrWhiteSpace(parsed.sttModel)) target.sttModel = parsed.sttModel;
            if (!string.IsNullOrWhiteSpace(parsed.ttsModel)) target.ttsModel = parsed.ttsModel;
            if (!string.IsNullOrWhiteSpace(parsed.ttsVoice)) target.ttsVoice = parsed.ttsVoice;
            if (!string.IsNullOrWhiteSpace(parsed.sttLanguage)) target.sttLanguage = parsed.sttLanguage;
        }
    }
}
