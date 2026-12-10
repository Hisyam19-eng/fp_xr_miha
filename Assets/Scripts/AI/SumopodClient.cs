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

        /// <summary>Transcribes WAV audio bytes using Sumopod's /audio/transcriptions endpoint.</summary>
        public static IEnumerator TranscribeAsync(
            SumopodConfigData config,
            byte[] wavBytes,
            Action<string> onSuccess,
            Action<string> onError)
        {
            if (config == null || !config.HasValidApiKey)
            {
                onError?.Invoke("API key Sumopod belum diatur.");
                yield break;
            }

            if (wavBytes == null || wavBytes.Length == 0)
            {
                onError?.Invoke("Audio kosong.");
                yield break;
            }

            List<IMultipartFormSection> form = new List<IMultipartFormSection>
            {
                new MultipartFormFileSection("file", wavBytes, "speech.wav", "audio/wav"),
                new MultipartFormDataSection("model", config.sttModel)
            };

            if (!string.IsNullOrWhiteSpace(config.sttLanguage))
            {
                form.Add(new MultipartFormDataSection("language", config.sttLanguage));
            }

            string url = $"{config.NormalizedBaseUrl}/audio/transcriptions";
            using (UnityWebRequest req = UnityWebRequest.Post(url, form))
            {
                req.SetRequestHeader("Authorization", $"Bearer {config.apiKey}");
                req.timeout = 30;
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke($"STT error ({req.responseCode}): {ExtractError(req)}");
                    yield break;
                }

                SttResponse parsed = JsonUtility.FromJson<SttResponse>(req.downloadHandler.text);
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
            if (config == null || !config.HasValidApiKey)
            {
                onError?.Invoke("API key Sumopod belum diatur.");
                yield break;
            }

            ChatRequest payload = new ChatRequest
            {
                model = config.chatModel,
                messages = messages
            };

            string json = JsonUtility.ToJson(payload);
            string url = $"{config.NormalizedBaseUrl}/chat/completions";

            using (UnityWebRequest req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(json);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", $"Bearer {config.apiKey}");
                req.timeout = 30;

                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke($"LLM error ({req.responseCode}): {ExtractError(req)}");
                    yield break;
                }

                ChatResponse parsed = JsonUtility.FromJson<ChatResponse>(req.downloadHandler.text);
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
            if (config == null || !config.HasValidApiKey)
            {
                onError?.Invoke("API key Sumopod belum diatur.");
                yield break;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                onError?.Invoke("Teks TTS kosong.");
                yield break;
            }

            TtsRequest payload = new TtsRequest
            {
                model = config.ttsModel,
                input = text,
                voice = config.ttsVoice,
                response_format = "wav"
            };

            string json = JsonUtility.ToJson(payload);
            string url = $"{config.NormalizedBaseUrl}/audio/speech";

            using (UnityWebRequest req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(json);
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", $"Bearer {config.apiKey}");
                req.timeout = 30;

                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    onError?.Invoke($"TTS error ({req.responseCode}): {ExtractError(req)}");
                    yield break;
                }

                AudioClip clip = WavUtility.ToAudioClip(req.downloadHandler.data, "MihaTTS");
                if (clip == null)
                {
                    onError?.Invoke("Gagal decode audio WAV dari TTS.");
                    yield break;
                }

                onSuccess?.Invoke(clip);
            }
        }

        private static string ExtractError(UnityWebRequest req)
        {
            string body = req.downloadHandler != null ? req.downloadHandler.text : null;
            return string.IsNullOrWhiteSpace(body) ? req.error : body;
        }
    }
}
