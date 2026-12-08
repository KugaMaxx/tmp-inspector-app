using System;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

public class ChatResponseProcessor
{
    private string rawBuffer = "";

    public bool TryParseResponse(string responseText, out string aiMessage)
    {
        aiMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(responseText))
        {
            return false;
        }

        ChatResponse response;
        try
        {
            response = JsonConvert.DeserializeObject<ChatResponse>(responseText);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"Failed to parse response: {e.Message}");
            return false;
        }

        if (response == null || response.output == null || response.output.Count == 0)
        {
            return false;
        }

        StringBuilder sb = new StringBuilder();
        foreach (ChatResponseOutput item in response.output)
        {
            if (item == null || item.type != "message" || item.content == null)
            {
                continue;
            }

            foreach (ChatResponseContent part in item.content)
            {
                if (part != null && part.type == "output_text" && !string.IsNullOrEmpty(part.text))
                {
                    sb.Append(part.text);
                }
            }
        }

        aiMessage = sb.ToString();
        return !string.IsNullOrWhiteSpace(aiMessage);
    }
    
    public bool TryParseStreamResponse(string newText, out string parsedContent)
    {
        parsedContent = string.Empty;
        if (string.IsNullOrEmpty(newText))
        {
            return false;
        }

        rawBuffer += newText;
        string[] lines = rawBuffer.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

        bool endsWithNewline = rawBuffer.EndsWith("\n");
        int completeLines = endsWithNewline ? lines.Length : lines.Length - 1;

        StringBuilder sb = new StringBuilder();
        bool hasContent = false;

        for (int i = 0; i < completeLines; i++)
        {
            string line = lines[i].Trim();
            if (!line.StartsWith("data: "))
            {
                continue;
            }

            string json = line.Substring(6).Trim();
            if (json == "[DONE]") continue;

            try
            {
                ChatResponseChunk chunk = JsonConvert.DeserializeObject<ChatResponseChunk>(json);
                if (chunk == null)
                {
                    continue;
                }

                // if (chunk.type == "response.completed")
                // {
                //     Debug.Log($"[response.completed raw] {json}");
                // }

                // Reasoning
                if (chunk.type == "response.output_item.added" && chunk.item?.type == "reasoning")
                {
                    sb.Append("<color=#AEAEAE>Thinking...</color>\n");
                    hasContent = true;
                }

                // Web search
                if (chunk.type == "response.output_item.added" && chunk.item?.type == "web_search_call")
                {
                    sb.Append("<color=#AEAEAE>Web searching...</color>\n");
                    hasContent = true;
                }

                // File search
                if (chunk.type == "response.output_item.added" && chunk.item?.type == "file_search_call")
                {
                    sb.Append("<color=#AEAEAE>File searching...</color>\n");
                    hasContent = true;
                }

                // Text
                if (chunk.type == "response.output_text.delta" && !string.IsNullOrEmpty(chunk.delta))
                {
                    sb.Append(chunk.delta);
                    hasContent = true;
                }
                
                // Annotations
                if (chunk.type == "response.completed" && chunk.response?.output != null)
                {
                    StringBuilder refs = new StringBuilder();
                    int refIndex = 1;
                    foreach (ChatResponseOutput item in chunk.response.output)
                    {
                        if (item == null || item.type != "message" || item.content == null)
                        {
                            continue;
                        }

                        foreach (ChatResponseContent part in item.content)
                        {
                            if (part?.annotations == null)
                            {
                                continue;
                            }

                            foreach (ChatResponseAnnotation ann in part.annotations)
                            {
                                if (ann == null)
                                {
                                    continue;
                                }

                                string label = !string.IsNullOrEmpty(ann.title) ? ann.title
                                             : !string.IsNullOrEmpty(ann.filename) ? ann.filename
                                             : !string.IsNullOrEmpty(ann.url) ? ann.url
                                             : "Reference";
                                string target = !string.IsNullOrEmpty(ann.url) ? ann.url
                                             : !string.IsNullOrEmpty(ann.filename) ? ann.filename
                                             : ann.fileId;

                                if (string.IsNullOrEmpty(target))
                                {
                                    refs.Append($"\n{refIndex}. {label}");
                                }
                                else
                                {
                                    refs.Append($"\n{refIndex}. [{label}]({target})");
                                }
                                refIndex++;
                            }
                        }
                    }

                    if (refs.Length > 0)
                    {
                        sb.Append("\n\n---\n**References**").Append(refs);
                        hasContent = true;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Failed to parse chunk: {json}. Error: {e.Message}");
            }
        }

        if (!endsWithNewline && lines.Length > 0)
        {
            rawBuffer = lines[lines.Length - 1]; // Keep incomplete line
        }
        else
        {
            rawBuffer = ""; // All processed
        }

        if (hasContent)
        {
            parsedContent = sb.ToString();
            return true;
        }

        return false;
    }
}
