using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace XRFixIt.AI
{
    /// <summary>Chat message payload for OpenRouter Chat Completions.</summary>
    [Serializable]
    public class OpenRouterChatMessage
    {
        public string role;
        public string content;

        public OpenRouterChatMessage() { }

        public OpenRouterChatMessage(string role, string content)
        {
            this.role = role;
            this.content = content;
        }
    }

    /// <summary>
    /// HTTP client for OpenRouter (/api/v1/chat/completions) supporting:
    /// 1. Speech-to-Text (STT) via multimodal input_audio (base64 WAV).
    /// 2. LLM Chat Completions with system guardrails and conversation history.
    /// </summary>
    public static class OpenRouterClient
    {
        private const int DefaultTimeoutSeconds = 25;

        [Serializable]
        private class ReasoningConfig
        {
            public int max_tokens = 0;
        }

        [Serializable]
        private class ChatRequest
        {
            public string model;
            public List<OpenRouterChatMessage> messages;
            public float temperature = 0.3f;
            public int max_tokens = 512;
            public ReasoningConfig reasoning = new ReasoningConfig();
        }

        [Serializable]
        private class ChatResponse
        {
            public ChatChoice[] choices;
            public ApiError error;
        }

        [Serializable]
        private class ChatChoice
        {
            public OpenRouterChatMessage message;
        }

        [Serializable]
        private class ApiError
        {
            public string message;
        }

        /// <summary>
        /// Transcribes 16-bit PCM WAV bytes to text using OpenRouter's multimodal input_audio support.
        /// </summary>
        public static IEnumerator TranscribeAsync(
            OpenRouterConfigData config,
            byte[] wavBytes,
            Action<string> onSuccess,
            Action<string> onError)
        {
            if (config == null || !config.CanMakeRequests)
            {
                onError?.Invoke("API key OpenRouter belum dikonfigurasi.");
                yield break;
            }

            if (wavBytes == null || wavBytes.Length == 0)
            {
                onError?.Invoke("Audio rekaman kosong.");
                yield break;
            }

            string base64Wav = Convert.ToBase64String(wavBytes);
            string languageHint = string.IsNullOrWhiteSpace(config.sttLanguage) ? "id" : config.sttLanguage;
            string sttInstruction =
                $"Transkripsikan ucapan dalam audio ini ke teks bahasa {languageHint} (boleh campur istilah teknis Inggris seperti RAM, CPU, heatsink, thermal paste, battery, casing, Miha). " +
                "Keluarkan HANYA hasil transkripsi persis seperti yang diucapkan user tanpa tanda kutip, tanpa komentar, dan tanpa menjawab pertanyaannya. " +
                "Jika audio hanya hening atau noise tanpa ucapan manusia yang jelas, balas tepat dengan: [EMPTY]";

            StringBuilder sb = new StringBuilder(base64Wav.Length + 768);
            sb.Append('{');
            sb.Append("\"model\":\"").Append(EscapeJson(config.EffectiveSttModel)).Append("\",");
            sb.Append("\"temperature\":0.0,");
            sb.Append("\"max_tokens\":512,");
            sb.Append("\"reasoning\":{\"max_tokens\":0},");
            sb.Append("\"messages\":[");
            sb.Append("{\"role\":\"user\",\"content\":[");
            sb.Append("{\"type\":\"text\",\"text\":\"").Append(EscapeJson(sttInstruction)).Append("\"},");
            sb.Append("{\"type\":\"input_audio\",\"input_audio\":{\"data\":\"")
              .Append(base64Wav)
              .Append("\",\"format\":\"wav\"}}");
            sb.Append("]}]");
            sb.Append('}');

            yield return PostChatCompletionRawJson(
                config,
                sb.ToString(),
                "STT",
                rawReply =>
                {
                    string cleaned = CleanTranscript(rawReply);
                    onSuccess?.Invoke(cleaned);
                },
                onError);
        }

        /// <summary>
        /// Sends a conversation (system prompt + history + user question) to OpenRouter /chat/completions.
        /// </summary>
        public static IEnumerator ChatCompletionAsync(
            OpenRouterConfigData config,
            List<OpenRouterChatMessage> messages,
            Action<string> onSuccess,
            Action<string> onError,
            float temperature = 0.3f,
            int maxTokens = 512)
        {
            if (config == null || !config.CanMakeRequests)
            {
                onError?.Invoke("API key OpenRouter belum dikonfigurasi.");
                yield break;
            }

            if (messages == null || messages.Count == 0)
            {
                onError?.Invoke("Pesan percakapan kosong.");
                yield break;
            }

            ChatRequest payload = new ChatRequest
            {
                model = config.EffectiveChatModel,
                messages = messages,
                temperature = temperature,
                max_tokens = maxTokens
            };

            string json = JsonUtility.ToJson(payload);
            yield return PostChatCompletionRawJson(config, json, "LLM", onSuccess, onError);
        }

        private static IEnumerator PostChatCompletionRawJson(
            OpenRouterConfigData config,
            string jsonBody,
            string stageLabel,
            Action<string> onSuccess,
            Action<string> onError)
        {
            string url = $"{config.NormalizedBaseUrl}/chat/completions";
            using (UnityWebRequest req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", $"Bearer {config.apiKey}");

                if (!string.IsNullOrWhiteSpace(config.httpReferer))
                {
                    req.SetRequestHeader("HTTP-Referer", config.httpReferer);
                }
                if (!string.IsNullOrWhiteSpace(config.appTitle))
                {
                    req.SetRequestHeader("X-Title", config.appTitle);
                }

                req.timeout = DefaultTimeoutSeconds;
                yield return req.SendWebRequest();

                string responseText = req.downloadHandler != null ? req.downloadHandler.text : string.Empty;
                if (req.result != UnityWebRequest.Result.Success)
                {
                    string apiMsg = TryExtractErrorMessage(responseText);
                    string detail = string.IsNullOrEmpty(apiMsg) ? req.error : apiMsg;
                    onError?.Invoke($"OpenRouter {stageLabel} error ({req.responseCode}): {detail}");
                    yield break;
                }

                ChatResponse parsed = ReadResponse<ChatResponse>(responseText);
                if (parsed != null && parsed.error != null && !string.IsNullOrWhiteSpace(parsed.error.message))
                {
                    onError?.Invoke($"OpenRouter {stageLabel} error: {parsed.error.message}");
                    yield break;
                }

                string reply = parsed != null &&
                               parsed.choices != null &&
                               parsed.choices.Length > 0 &&
                               parsed.choices[0].message != null
                    ? parsed.choices[0].message.content
                    : string.Empty;

                onSuccess?.Invoke(reply != null ? reply.Trim() : string.Empty);
            }
        }

        private static string CleanTranscript(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string trimmed = raw.Trim().Trim('"', '\'', '“', '”');
            if (trimmed.Equals("[EMPTY]", StringComparison.OrdinalIgnoreCase) ||
                trimmed.IndexOf("[EMPTY]", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return string.Empty;
            }
            return trimmed;
        }

        private static string TryExtractErrorMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return string.Empty;
            ChatResponse parsed = ReadResponse<ChatResponse>(body);
            return parsed != null && parsed.error != null ? (parsed.error.message ?? string.Empty) : string.Empty;
        }

        private static T ReadResponse<T>(string body) where T : class
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                return JsonUtility.FromJson<T>(body);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;

            StringBuilder sb = new StringBuilder(value.Length + 16);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
