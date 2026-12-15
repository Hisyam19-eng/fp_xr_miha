using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace XRFixIt.AI
{
    /// <summary>Chat message payload for OpenAI-compatible Chat Completions.</summary>
    [Serializable]
    public class SumopodChatMessage
    {
        public string role;
        public string content;

        public SumopodChatMessage() { }

        public SumopodChatMessage(string role, string content)
        {
            this.role = role;
            this.content = content;
        }
    }

    /// <summary>
    /// OpenAI-compatible HTTP client for Sumopod (STT via /audio/transcriptions,
    /// LLM via /chat/completions, and TTS via /audio/speech).
    /// </summary>
    public static class SumopodClient
    {
        [Serializable]
        private class ChatRequest
        {
            public string model;
            public List<SumopodChatMessage> messages;
            public float temperature = 0.4f;
            public int max_tokens = 220;
        }

        [Serializable]
        private sealed class DeepSeekChatRequest : ChatRequest
        {
            public ThinkingMode thinking = new ThinkingMode();
        }

        [Serializable]
        private sealed class ThinkingMode
        {
            public string type = "disabled";
        }

        [Serializable]
        private class ChatResponse
        {
            public ChatChoice[] choices;
        }

        [Serializable]
        private class ChatChoice
        {
            public SumopodChatMessage message;
        }

        [Serializable]
        private class SttResponse
        {
            public string text;
        }

        [Serializable]
        private class TtsRequest
        {
            public string model;
            public string input;
            public string voice;
            public string response_format = "wav";
        }

        [Serializable]
        private sealed class DeepSeekTtsRequest
        {
            public string text;
            public string voice_id;
            public string format = "pcm";
        }

        /// <summary>Transcribes WAV audio bytes using Sumopod's /audio/transcriptions endpoint.</summary>
        public static IEnumerator TranscribeAsync(
            SumopodConfigData config,
            byte[] wavBytes,
            Action<string> onSuccess,
            Action<string> onError)
        {
            if (config == null || !config.CanMakeRequests)
            {
                onError?.Invoke("Layanan Miha belum dikonfigurasi.");
                yield break;
            }

            if (wavBytes == null || wavBytes.Length == 0)
            {
                onError?.Invoke("Audio kosong.");
                yield break;
            }

            List<IMultipartFormSection> form = new List<IMultipartFormSection>
            {
                new MultipartFormFileSection("file", wavBytes, "speech.wav", "audio/wav")
            };

            if (!config.UsesDeepSeek)
            {
                form.Add(new MultipartFormDataSection("model", config.sttModel));
                if (!string.IsNullOrWhiteSpace(config.sttLanguage))
                    form.Add(new MultipartFormDataSection("language", config.sttLanguage));
            }

            string path = config.UsesDeepSeek ? "/tools/asr" : "/audio/transcriptions";
            string url = config.NormalizedBaseUrl + path;
            using (UnityWebRequest req = UnityWebRequest.Post(url, form))
            {
                ConfigureRequest(req, config);
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke($"STT error ({req.responseCode}): {req.error}");
                    yield break;
                }

                SttResponse parsed = ReadResponse<SttResponse>(req.downloadHandler.text);
                onSuccess?.Invoke(parsed != null ? (parsed.text ?? string.Empty).Trim() : string.Empty);
            }
        }

        /// <summary>Sends a conversation to Sumopod's /chat/completions endpoint.</summary>
        public static IEnumerator ChatCompletionAsync(
            SumopodConfigData config,
            List<SumopodChatMessage> messages,
            Action<string> onSuccess,
            Action<string> onError)
        {
            if (config == null || !config.CanMakeRequests)
            {
                onError?.Invoke("Layanan Miha belum dikonfigurasi.");
                yield break;
            }

            ChatRequest payload = config.UsesDeepSeek ? new DeepSeekChatRequest() : new ChatRequest();
            payload.model = config.chatModel;
            payload.messages = messages;
            if (config.UsesDeepSeek) payload.max_tokens = 120;

            string json = JsonUtility.ToJson(payload);
            string url = $"{config.NormalizedBaseUrl}/chat/completions";

            using (UnityWebRequest req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(json);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                ConfigureRequest(req, config);

                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke($"LLM error ({req.responseCode}): {req.error}");
                    yield break;
                }

                ChatResponse parsed = ReadResponse<ChatResponse>(req.downloadHandler.text);
                string reply = parsed != null && parsed.choices != null && parsed.choices.Length > 0 && parsed.choices[0].message != null
                    ? parsed.choices[0].message.content
                    : string.Empty;
                onSuccess?.Invoke(reply != null ? reply.Trim() : string.Empty);
            }
        }

        /// <summary>Synthesizes speech from text via Sumopod's /audio/speech endpoint (WAV format).</summary>
        public static IEnumerator TextToSpeechAsync(
            SumopodConfigData config,
            string text,
            Action<AudioClip> onSuccess,
            Action<string> onError)
        {
            if (config == null || !config.CanMakeRequests)
            {
                onError?.Invoke("Layanan Miha belum dikonfigurasi.");
                yield break;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                onError?.Invoke("Teks TTS kosong.");
                yield break;
            }

            string json = config.UsesDeepSeek
                ? JsonUtility.ToJson(new DeepSeekTtsRequest { text = text, voice_id = config.ttsVoice })
                : JsonUtility.ToJson(new TtsRequest { model = config.ttsModel, input = text, voice = config.ttsVoice });
            string path = config.UsesDeepSeek ? "/tools/tts" : "/audio/speech";
            string url = config.NormalizedBaseUrl + path;

            using (UnityWebRequest req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(json);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                ConfigureRequest(req, config);

                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke($"TTS error ({req.responseCode}): {req.error}");
                    yield break;
                }

                AudioClip clip = config.UsesDeepSeek
                    ? WavUtility.FromPcmBytes(req.downloadHandler.data, 1, 24000, "MihaTTS")
                    : WavUtility.ToAudioClip(req.downloadHandler.data, "MihaTTS");
                if (clip == null)
                {
                    onError?.Invoke("Audio dari layanan suara tidak dapat diputar.");
                    yield break;
                }

                onSuccess?.Invoke(clip);
            }
        }

        private static T ReadResponse<T>(string body) where T : class
        {
            try
            {
                return JsonUtility.FromJson<T>(body);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static void ConfigureRequest(UnityWebRequest request, SumopodConfigData config)
        {
            if (!config.UsesBackend)
                request.SetRequestHeader("Authorization", $"Bearer {config.apiKey}");
            request.timeout = 20;
        }
    }
}
