using System.Collections.Generic;

public class ChatRequestBuilder
{
    private readonly ChatRequest request;

    public ChatRequestBuilder(string model)
    {
        request = new ChatRequest
        {
            model = model,
            input = new List<ChatRequestInput>()
        };
    }

    public ChatRequest GetRequest() => request;

    public ChatRequestBuilder AddText(string role, string content)
    {
        if (string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(content))
        {
            return this;
        }

        string contentType = role == "assistant" ? "output_text" : "input_text";

        ChatRequestInput message = new ChatRequestInput
        {
            type = "message",
            role = role,
            content = new List<ChatRequestContent>
            {
                new ChatRequestContent
                {
                    type = contentType,
                    text = content
                }
            }
        };

        request.input.Add(message);
        return this;
    }

    public ChatRequestBuilder AddImage(string role, string imageUrl)
    {
        if (string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(imageUrl))
        {
            return this;
        }

        ChatRequestInput message = new ChatRequestInput
        {
            type = "message",
            role = role,
            content = new List<ChatRequestContent>
            {
                new ChatRequestContent
                {
                    type = "input_image",
                    image_url = imageUrl
                }
            }
        };

        request.input.Add(message);
        return this;
    }
    
    public ChatRequestBuilder ConfigureTools(
        bool thinking,
        bool webSearch,
        bool fileSearch,
        List<string> vectorStoreIds)
    {
        List<ChatRequestTool> tools = new List<ChatRequestTool>();
                       
        request.reasoning = thinking ? new ChatRequestReasoning { effort = "medium" } : null;

        if (webSearch)
        {
            tools.Add(new ChatRequestTool
            {
                type = "web_search"
            });
        }

        if (fileSearch && vectorStoreIds != null && vectorStoreIds.Count > 0)
        {
            tools.Add(new ChatRequestTool
            {
                type = "file_search",
                vector_store_ids = new List<string>(vectorStoreIds)
            });
        }

        request.tools = tools.Count > 0 ? tools : null;

        return this;
    }
}
