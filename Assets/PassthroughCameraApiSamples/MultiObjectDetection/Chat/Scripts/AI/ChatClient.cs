using System;
using System.Collections;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

public class ChatClient
{
    private readonly string apiUrl;
    private readonly string apiKey;

    public ChatClient(string apiUrl, string apiKey)
    {
        this.apiUrl = apiUrl;
        this.apiKey = apiKey;
    }

    public UnityWebRequest CreateUnityWebRequest(ChatRequest request)
    {
        if (string.IsNullOrWhiteSpace(apiUrl))
        {
            return null;
        }

        string jsonBody = JsonConvert.SerializeObject(request);
        UnityWebRequest webRequest = UnityWebRequest.PostWwwForm(apiUrl, jsonBody);

        webRequest.SetRequestHeader("Authorization", $"Bearer {apiKey}");
        webRequest.SetRequestHeader("Content-Type", "application/json");

        webRequest.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody));
        webRequest.downloadHandler = new DownloadHandlerBuffer();

        return webRequest;
    }

    public IEnumerator SendRequestCoroutine(
        ChatRequest request,
        Action<string> onSuccess,
        Action<string> onError)
    {
        using (UnityWebRequest requestWeb = CreateUnityWebRequest(request))
        {
            if (requestWeb == null)
            {
                onError?.Invoke("Invalid API URL.");
                yield break;
            }

            yield return requestWeb.SendWebRequest();

            if (requestWeb.result != UnityWebRequest.Result.Success)
            {
                onError?.Invoke($"Error: {requestWeb.error}\nResponse: {requestWeb.downloadHandler.text}");
                yield break;
            }

            ChatResponseProcessor processor = new ChatResponseProcessor();
            if (!processor.TryParseResponse(requestWeb.downloadHandler.text, out string aiMessage))
            {
                onError?.Invoke("Failed to extract AI message from response.");
                yield break;
            }

            onSuccess?.Invoke(aiMessage);
        }
    }
    
    public IEnumerator SendStreamRequestCoroutine(
        ChatRequest request,
        Action<string> onChunk,
        Action<string> onComplete,
        Action<string> onError)
    {
        request.stream = true;
        ChatResponseProcessor processor = new ChatResponseProcessor();
        using (UnityWebRequest webRequest = CreateUnityWebRequest(request))
        {
            if (webRequest == null)
            {
                onError?.Invoke("Invalid API URL.");
                yield break;
            }

            var asyncOperation = webRequest.SendWebRequest();
            int lastPosition = 0;
            
            while (!asyncOperation.isDone)
            {
                string currentText = webRequest.downloadHandler.text;
                if (currentText != null && currentText.Length > lastPosition)
                {
                    string newText = currentText.Substring(lastPosition);
                    lastPosition = currentText.Length;
                    if (processor.TryParseStreamResponse(newText, out string chunkContent))
                    {
                        onChunk?.Invoke(chunkContent);
                    }
                }
                yield return null;
            }

            string finalText = webRequest.downloadHandler.text;
            if (webRequest.result != UnityWebRequest.Result.Success)
            {
                onError?.Invoke($"Error: {webRequest.error}\nResponse: {finalText}");
                yield break;
            }

            if (finalText != null && finalText.Length > lastPosition)
            {
                string newText = finalText.Substring(lastPosition);
                if (processor.TryParseStreamResponse(newText, out string chunkContent))
                {
                    onChunk?.Invoke(chunkContent);
                }
            }

            onComplete?.Invoke(null);
        }
    }
}
