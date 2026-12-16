using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        private const string FallbackTtsModel = "google/gemini-2.5-flash-tts";
        private const string FallbackTtsVoice = "Kore";

        [Serializable]
        private class ReasoningConfig
        {
            public string effort = "none";
            public bool exclude = true;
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
        private class ChatRequestNoReasoning
        {
            public string model;
            public List<OpenRouterChatMessage> messages;
            public float temperature = 0.3f;
            public int max_tokens = 512;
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
            public string finish_reason;
        }

        [Serializable]
        private class ApiError
        {
            public string message;
        }

        [Serializable]
        private class TranscriptionResponse
        {
            public string text;
            public ApiError error;
        }

        /// <summary>
        /// Transcribes 16-bit PCM WAV bytes to text via OpenRouter.
        /// Automatically routes dedicated STT models (e.g. openai/whisper-large-v3-turbo)
        /// to /audio/transcriptions and multimodal chat models (e.g. google/gemini-2.5-flash)
        /// to /chat/completions with input_audio.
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

            string sttModel = config.EffectiveSttModel;
            string base64Wav = Convert.ToBase64String(wavBytes);
            string languageHint = string.IsNullOrWhiteSpace(config.sttLanguage) ? "id" : config.sttLanguage;

            if (IsDedicatedTranscriptionModel(sttModel))
            {
                yield return TranscribeViaAudioEndpointAsync(config, sttModel, base64Wav, languageHint, onSuccess, onError);
                yield break;
            }

            string sttInstruction =
                $"Transkripsikan ucapan dalam audio ini ke teks bahasa {languageHint} (boleh campur istilah teknis Inggris seperti RAM, CPU, heatsink, thermal paste, battery, casing, Miha). " +
                "Keluarkan HANYA hasil transkripsi persis seperti yang diucapkan user tanpa tanda kutip, tanpa komentar, dan tanpa menjawab pertanyaannya. " +
                "Jika audio hanya hening atau noise tanpa ucapan manusia yang jelas, balas tepat dengan: [EMPTY]";

            StringBuilder sb = new StringBuilder(base64Wav.Length + 768);
            sb.Append('{');
            sb.Append("\"model\":\"").Append(EscapeJson(sttModel)).Append("\",");
            sb.Append("\"temperature\":0.0,");
            sb.Append("\"max_tokens\":512,");
            sb.Append("\"reasoning\":{\"effort\":\"none\",\"exclude\":true},");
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

        private static bool IsDedicatedTranscriptionModel(string modelId)
        {
            if (string.IsNullOrWhiteSpace(modelId)) return false;
            string lower = modelId.ToLowerInvariant();
            return lower.Contains("whisper") ||
                   lower.Contains("transcribe") ||
                   lower.Contains("parakeet") ||
                   lower.Contains("scribe") ||
                   lower.Contains("chirp") ||
                   lower.Contains("-asr") ||
                   lower.Contains("/asr") ||
                   lower.Contains("-stt") ||
                   lower.Contains("/stt");
        }

        private static IEnumerator TranscribeViaAudioEndpointAsync(
            OpenRouterConfigData config,
            string sttModel,
            string base64Wav,
            string languageHint,
            Action<string> onSuccess,
            Action<string> onError)
        {
            StringBuilder sb = new StringBuilder(base64Wav.Length + 256);
            sb.Append('{');
            sb.Append("\"model\":\"").Append(EscapeJson(sttModel)).Append("\",");
            sb.Append("\"input_audio\":{\"data\":\"").Append(base64Wav).Append("\",\"format\":\"wav\"},");
            if (!string.IsNullOrWhiteSpace(languageHint))
            {
                sb.Append("\"language\":\"").Append(EscapeJson(languageHint)).Append("\",");
            }
            sb.Append("\"response_format\":\"json\",");
            sb.Append("\"temperature\":0.0");
            sb.Append('}');

            string url = $"{config.NormalizedBaseUrl}/audio/transcriptions";
            using (UnityWebRequest req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(sb.ToString());
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                ApplyCommonHeaders(req, config);
                req.timeout = DefaultTimeoutSeconds;

                yield return req.SendWebRequest();

                string responseText = req.downloadHandler != null ? req.downloadHandler.text : string.Empty;
                if (req.result != UnityWebRequest.Result.Success)
                {
                    string apiMsg = TryExtractErrorMessage(responseText);
                    string detail = string.IsNullOrEmpty(apiMsg) ? req.error : apiMsg;
                    onError?.Invoke($"OpenRouter STT error ({req.responseCode}): {detail}");
                    yield break;
                }

                TranscriptionResponse parsed = ReadResponse<TranscriptionResponse>(responseText);
                if (parsed != null && parsed.error != null && !string.IsNullOrWhiteSpace(parsed.error.message))
                {
                    onError?.Invoke($"OpenRouter STT error: {parsed.error.message}");
                    yield break;
                }

                string transcript = parsed != null ? CleanTranscript(parsed.text) : string.Empty;
                onSuccess?.Invoke(transcript);
            }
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

            int effectiveMaxTokens = Mathf.Clamp(maxTokens, 256, 1024);
            ChatRequest payload = new ChatRequest
            {
                model = config.EffectiveChatModel,
                messages = messages,
                temperature = temperature,
                max_tokens = effectiveMaxTokens
            };

            string firstReply = null;
            string firstError = null;
            long firstCode = 0;
            yield return PostChatCompletionRawJsonDetailed(
                config,
                JsonUtility.ToJson(payload),
                "LLM",
                reply => firstReply = reply,
                (code, err) =>
                {
                    firstCode = code;
                    firstError = err;
                });

            string cleanedFirst = StripThinkTags(firstReply);
            if (!string.IsNullOrWhiteSpace(cleanedFirst))
            {
                onSuccess?.Invoke(cleanedFirst);
                yield break;
            }

            // Retry once without the reasoning parameter and with a larger token budget if empty content or 400.
            bool shouldRetry = string.IsNullOrEmpty(firstError) || firstCode == 400 || firstCode == 422;
            if (!shouldRetry)
            {
                onError?.Invoke(firstError);
                yield break;
            }

            Debug.LogWarning($"[OpenRouterClient] LLM percobaan pertama kosong/400 (code={firstCode}, err={firstError}). Mengulang tanpa parameter reasoning...");
            ChatRequestNoReasoning retryPayload = new ChatRequestNoReasoning
            {
                model = config.EffectiveChatModel,
                messages = messages,
                temperature = temperature,
                max_tokens = Mathf.Clamp(effectiveMaxTokens * 2, 512, 1024)
            };

            yield return PostChatCompletionRawJson(
                config,
                JsonUtility.ToJson(retryPayload),
                "LLM",
                retryReply => onSuccess?.Invoke(StripThinkTags(retryReply)),
                onError);
        }

        /// <summary>
        /// Synthesizes spoken audio for Miha's reply via OpenRouter /audio/speech.
        /// Automatically handles WAV, raw 24 kHz 16-bit PCM, and MP3 fallback, returning a mono AudioClip
        /// ready for 3D spatial playback on Miha's AudioSource.
        /// </summary>
        public static IEnumerator SynthesizeSpeechAsync(
            OpenRouterConfigData config,
            string text,
            Action<AudioClip> onSuccess,
            Action<string> onError)
        {
            if (config == null || !config.CanMakeRequests || !config.enableTts)
            {
                onError?.Invoke("TTS OpenRouter tidak aktif atau belum dikonfigurasi.");
                yield break;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                onError?.Invoke("Teks TTS kosong.");
                yield break;
            }

            string preferredFormat = config.EffectiveTtsFormat;
            string[] formatsToTry = preferredFormat == "wav"
                ? new[] { "wav", "pcm", "mp3" }
                : preferredFormat == "pcm"
                    ? new[] { "pcm", "wav", "mp3" }
                    : new[] { preferredFormat, "wav", "pcm" };

            string lastError = "TTS gagal menghasilkan audio.";
            string primaryModel = config.EffectiveTtsModel;
            string primaryVoice = config.EffectiveTtsVoice;
            float speed = config.EffectiveTtsSpeed;

            for (int attempt = 0; attempt < formatsToTry.Length; attempt++)
            {
                string fmt = formatsToTry[attempt];
                AudioClip decoded = null;
                string attemptErr = null;
                long statusCode = 0;

                yield return RequestSpeechFormatAsync(
                    config,
                    primaryModel,
                    primaryVoice,
                    speed,
                    text.Trim(),
                    fmt,
                    clip => decoded = clip,
                    (code, err) =>
                    {
                        statusCode = code;
                        attemptErr = err;
                    });

                if (decoded != null)
                {
                    onSuccess?.Invoke(decoded);
                    yield break;
                }

                lastError = string.IsNullOrEmpty(attemptErr) ? lastError : attemptErr;
                if (statusCode == 401 || statusCode == 402 || statusCode == 403)
                {
                    break;
                }
            }

            // Automatic fallback to verified OpenRouter speech model/voice if custom ttsModel or ttsVoice failed.
            bool needsFallback =
                !string.Equals(primaryModel, FallbackTtsModel, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(primaryVoice, FallbackTtsVoice, StringComparison.OrdinalIgnoreCase);
            if (needsFallback)
            {
                Debug.LogWarning($"[OpenRouterClient] TTS primer ({primaryModel}/{primaryVoice}) gagal: {lastError}. Mencoba fallback {FallbackTtsModel}/{FallbackTtsVoice}...");
                AudioClip fallbackClip = null;
                string fallbackErr = null;
                yield return RequestSpeechFormatAsync(
                    config,
                    FallbackTtsModel,
                    FallbackTtsVoice,
                    1.0f,
                    text.Trim(),
                    "wav",
                    clip => fallbackClip = clip,
                    (_, err) => fallbackErr = err);

                if (fallbackClip != null)
                {
                    onSuccess?.Invoke(fallbackClip);
                    yield break;
                }
                if (!string.IsNullOrEmpty(fallbackErr))
                {
                    lastError = $"{lastError} | Fallback: {fallbackErr}";
                }
            }

            onError?.Invoke(lastError);
        }

        private static IEnumerator RequestSpeechFormatAsync(
            OpenRouterConfigData config,
            string ttsModel,
            string ttsVoice,
            float ttsSpeed,
            string text,
            string responseFormat,
            Action<AudioClip> onSuccess,
            Action<long, string> onError)
        {
            StringBuilder sb = new StringBuilder(text.Length + 256);
            sb.Append('{');
            sb.Append("\"model\":\"").Append(EscapeJson(ttsModel)).Append("\",");
            sb.Append("\"input\":\"").Append(EscapeJson(text)).Append("\",");
            if (!string.IsNullOrWhiteSpace(ttsVoice))
            {
                sb.Append("\"voice\":\"").Append(EscapeJson(ttsVoice)).Append("\",");
            }
            sb.Append("\"response_format\":\"").Append(EscapeJson(responseFormat)).Append("\"");
            if (Mathf.Abs(ttsSpeed - 1.0f) > 0.01f)
            {
                sb.Append(",\"speed\":").Append(ttsSpeed.ToString("0.##", CultureInfo.InvariantCulture));
            }
            sb.Append('}');

            string url = $"{config.NormalizedBaseUrl}/audio/speech";
            using (UnityWebRequest req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(sb.ToString());
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                ApplyCommonHeaders(req, config);
                req.timeout = DefaultTimeoutSeconds;

                yield return req.SendWebRequest();

                byte[] data = req.downloadHandler != null ? req.downloadHandler.data : null;
                if (req.result != UnityWebRequest.Result.Success)
                {
                    string bodyText = data != null && data.Length > 0 ? Encoding.UTF8.GetString(data) : string.Empty;
                    string apiMsg = TryExtractErrorMessage(bodyText);
                    string detail = string.IsNullOrEmpty(apiMsg) ? req.error : apiMsg;
                    onError?.Invoke(req.responseCode, $"OpenRouter TTS error ({req.responseCode}): {detail}");
                    yield break;
                }

                if (data == null || data.Length < 16)
                {
                    onError?.Invoke(req.responseCode, "Respons audio TTS kosong.");
                    yield break;
                }

                string contentType = (req.GetResponseHeader("Content-Type") ?? string.Empty).ToLowerInvariant();
                if (contentType.Contains("application/json") || data[0] == (byte)'{')
                {
                    string jsonText = Encoding.UTF8.GetString(data);
                    string apiMsg = TryExtractErrorMessage(jsonText);
                    onError?.Invoke(req.responseCode, string.IsNullOrEmpty(apiMsg) ? "Respons TTS bukan audio." : apiMsg);
                    yield break;
                }

                // 1) WAV (RIFF header)
                if (IsRiffWav(data))
                {
                    AudioClip wavClip = WavUtility.ToAudioClip(data, "MihaTtsReply", forceMono: true);
                    if (wavClip != null)
                    {
                        onSuccess?.Invoke(wavClip);
                        yield break;
                    }
                }

                // 2) Raw 16-bit 24 kHz mono PCM
                if (contentType.Contains("pcm") || (responseFormat == "pcm" && !IsLikelyMp3(data, contentType)))
                {
                    AudioClip pcmClip = WavUtility.FromPcmBytes(data, 1, 24000, "MihaTtsReply", forceMono: true);
                    if (pcmClip != null)
                    {
                        onSuccess?.Invoke(pcmClip);
                        yield break;
                    }
                }

                // 3) MP3 / MPEG fallback via UnityWebRequestMultimedia
                if (IsLikelyMp3(data, contentType) || responseFormat == "mp3")
                {
                    AudioClip mp3Clip = null;
                    yield return DecodeCompressedAudioAsync(data, ".mp3", AudioType.MPEG, c => mp3Clip = c);
                    if (mp3Clip != null)
                    {
                        onSuccess?.Invoke(mp3Clip);
                        yield break;
                    }
                }

                onError?.Invoke(req.responseCode, $"Format audio TTS tidak didukung ({contentType}, {data.Length} bytes).");
            }
        }

        private static bool IsRiffWav(byte[] data)
        {
            return data != null && data.Length >= 12 &&
                   data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F' &&
                   data[8] == (byte)'W' && data[9] == (byte)'A' && data[10] == (byte)'V' && data[11] == (byte)'E';
        }

        private static bool IsLikelyMp3(byte[] data, string contentType)
        {
            if (!string.IsNullOrEmpty(contentType) && (contentType.Contains("mpeg") || contentType.Contains("mp3")))
            {
                return true;
            }
            if (data == null || data.Length < 3) return false;
            bool hasId3 = data[0] == (byte)'I' && data[1] == (byte)'D' && data[2] == (byte)'3';
            bool hasFrameSync = data[0] == 0xFF && (data[1] & 0xE0) == 0xE0;
            return hasId3 || hasFrameSync;
        }

        private static IEnumerator DecodeCompressedAudioAsync(
            byte[] audioBytes,
            string extension,
            AudioType audioType,
            Action<AudioClip> onDecoded)
        {
            string tempPath = Path.Combine(Application.temporaryCachePath, $"miha_tts_{Guid.NewGuid():N}{extension}");
            try
            {
                File.WriteAllBytes(tempPath, audioBytes);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[OpenRouterClient] Gagal menulis file temp TTS: {ex.Message}");
                onDecoded?.Invoke(null);
                yield break;
            }

            string fileUri = new Uri(tempPath).AbsoluteUri;
            using (UnityWebRequest audioReq = UnityWebRequestMultimedia.GetAudioClip(fileUri, audioType))
            {
                yield return audioReq.SendWebRequest();
                AudioClip clip = null;
                if (audioReq.result == UnityWebRequest.Result.Success)
                {
                    clip = DownloadHandlerAudioClip.GetContent(audioReq);
                    if (clip != null)
                    {
                        clip.name = "MihaTtsReply";
                        clip = WavUtility.DownmixToMono(clip);
                    }
                }
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                onDecoded?.Invoke(clip);
            }
        }

        private static IEnumerator PostChatCompletionRawJson(
            OpenRouterConfigData config,
            string jsonBody,
            string stageLabel,
            Action<string> onSuccess,
            Action<string> onError)
        {
            yield return PostChatCompletionRawJsonDetailed(
                config,
                jsonBody,
                stageLabel,
                onSuccess,
                (_, err) => onError?.Invoke(err));
        }

        private static IEnumerator PostChatCompletionRawJsonDetailed(
            OpenRouterConfigData config,
            string jsonBody,
            string stageLabel,
            Action<string> onSuccess,
            Action<long, string> onError)
        {
            string url = $"{config.NormalizedBaseUrl}/chat/completions";
            using (UnityWebRequest req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                ApplyCommonHeaders(req, config);
                req.timeout = DefaultTimeoutSeconds;
                yield return req.SendWebRequest();

                string responseText = req.downloadHandler != null ? req.downloadHandler.text : string.Empty;
                if (req.result != UnityWebRequest.Result.Success)
                {
                    string apiMsg = TryExtractErrorMessage(responseText);
                    string detail = string.IsNullOrEmpty(apiMsg) ? req.error : apiMsg;
                    onError?.Invoke(req.responseCode, $"OpenRouter {stageLabel} error ({req.responseCode}): {detail}");
                    yield break;
                }

                ChatResponse parsed = ReadResponse<ChatResponse>(responseText);
                if (parsed != null && parsed.error != null && !string.IsNullOrWhiteSpace(parsed.error.message))
                {
                    onError?.Invoke(req.responseCode, $"OpenRouter {stageLabel} error: {parsed.error.message}");
                    yield break;
                }

                string reply = parsed != null &&
                               parsed.choices != null &&
                               parsed.choices.Length > 0 &&
                               parsed.choices[0].message != null
                    ? parsed.choices[0].message.content
                    : string.Empty;

                if (string.IsNullOrWhiteSpace(reply) && parsed != null && parsed.choices != null && parsed.choices.Length > 0)
                {
                    Debug.LogWarning($"[OpenRouterClient] {stageLabel} content kosong (finish_reason={parsed.choices[0].finish_reason}).");
                }

                onSuccess?.Invoke(reply != null ? reply.Trim() : string.Empty);
            }
        }

        private static string StripThinkTags(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw;
            while (true)
            {
                int start = s.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
                if (start < 0) break;
                int end = s.IndexOf("</think>", start, StringComparison.OrdinalIgnoreCase);
                if (end < 0)
                {
                    s = s.Substring(0, start);
                    break;
                }
                s = s.Remove(start, (end + "</think>".Length) - start);
            }
            return s.Trim();
        }

        private static void ApplyCommonHeaders(UnityWebRequest req, OpenRouterConfigData config)
        {
            req.SetRequestHeader("Authorization", $"Bearer {config.apiKey}");
            if (!string.IsNullOrWhiteSpace(config.httpReferer))
            {
                req.SetRequestHeader("HTTP-Referer", config.httpReferer);
            }
            if (!string.IsNullOrWhiteSpace(config.appTitle))
            {
                req.SetRequestHeader("X-Title", config.appTitle);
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
