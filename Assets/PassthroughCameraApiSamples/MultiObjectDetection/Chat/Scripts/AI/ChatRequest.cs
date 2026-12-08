using System.Collections.Generic;
using Newtonsoft.Json;

public class ChatRequestContent
{
    [JsonProperty("type")] 
    public string type; // "input_text" / "input_image"

    [JsonProperty("text", NullValueHandling = NullValueHandling.Ignore)]
    public string text;
    
    [JsonProperty("image_url", NullValueHandling = NullValueHandling.Ignore)]
    public string image_url;
}

public class ChatRequestInput
{
    [JsonProperty("type")]
    public string type; // "message"

    [JsonProperty("role")] 
    public string role; // "system" / "user"

    [JsonProperty("content")] 
    public List<ChatRequestContent> content;
}

public class ChatRequest
{
    [JsonProperty("model")] 
    public string model;

    [JsonProperty("input")] 
    public List<ChatRequestInput> input;

    [JsonProperty("tools", NullValueHandling = NullValueHandling.Ignore)]
    public List<ChatRequestTool> tools;

    [JsonProperty("reasoning", NullValueHandling = NullValueHandling.Ignore)]
    public ChatRequestReasoning reasoning;

    [JsonProperty("stream", NullValueHandling = NullValueHandling.Ignore)]
    public bool stream;
}

public class ChatRequestTool
{
    [JsonProperty("type")] 
    public string type; // "web_search" / "file_search"

    // Only used by file_search; omitted for web_search.
    [JsonProperty("vector_store_ids", NullValueHandling = NullValueHandling.Ignore)]
    public List<string> vector_store_ids;
}

public class ChatRequestReasoning
{
    [JsonProperty("effort")] 
    public string effort; // "none" / "low" / "medium" / "high"
}
