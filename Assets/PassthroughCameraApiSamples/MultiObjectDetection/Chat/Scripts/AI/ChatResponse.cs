using System.Collections.Generic;
using Newtonsoft.Json;

public class ChatResponseContent
{
    [JsonProperty("type")] 
    public string type; // "output_text"

    [JsonProperty("text")] 
    public string text;

    [JsonProperty("annotations", NullValueHandling = NullValueHandling.Ignore)]
    public List<ChatResponseAnnotation> annotations;
}

public class ChatResponseOutput
{
    [JsonProperty("type")] 
    public string type; // "message" / "web_search_call" / "file_search_call" / "reasoning" ...
    
    [JsonProperty("role")] 
    public string role; // "assistant""
    
    [JsonProperty("content")] 
    public List<ChatResponseContent> content;
}

public class ChatResponse
{
    [JsonProperty("output")] 
    public List<ChatResponseOutput> output;
}

public class ChatResponseChunk
{
    [JsonProperty("type")] 
    public string type;

    [JsonProperty("delta")] 
    public string delta;

    [JsonProperty("item", NullValueHandling = NullValueHandling.Ignore)]
    public ChatResponseItem item; // only when type == "response.output_item.added"

    [JsonProperty("response", NullValueHandling = NullValueHandling.Ignore)]
    public ChatResponse response; // only when type == "response.completed"
}

public class ChatResponseItem
{
    [JsonProperty("type")] 
    public string type; // "message" / "web_search_call" / "file_search_call" / "reasoning" ...
    
    [JsonProperty("role")] 
    public string role; // "assistant""
    
    [JsonProperty("content")] 
    public List<ChatResponseContent> content;
}

public class ChatResponseAnnotation
{
    [JsonProperty("type")] 
    public string type; // "url_citation" / "file_citation"

    [JsonProperty("start_index")] 
    public int startIndex;

    [JsonProperty("end_index")] 
    public int endIndex;

    [JsonProperty("text")] 
    public string text;

    [JsonProperty("url")] 
    public string url;

    [JsonProperty("title")] 
    public string title;

    [JsonProperty("snippet")] 
    public string snippet;

    [JsonProperty("file_id")] 
    public string fileId;

    [JsonProperty("filename")] 
    public string filename;

    [JsonProperty("page_number")] 
    public int? pageNumber;

    [JsonProperty("chunk_index")] 
    public int? chunkIndex;
}
