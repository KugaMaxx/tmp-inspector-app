using System.Collections.Generic;

public class ChatRequestBuilder
{
    private readonly ChatRequest m_request;

    public ChatRequestBuilder(string model)
    {
        m_request = new ChatRequest
        {
            model = model,
            input = new List<ChatRequestInput>()
        };
    }

    public ChatRequest GetRequest() => m_request;

    public ChatRequestBuilder AddMessage(string role, string text, IReadOnlyList<string> imageUrls = null)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return this;
        }

        var content = new List<ChatRequestContent>();

        if (!string.IsNullOrWhiteSpace(text))
        {
            content.Add(new ChatRequestContent
            {
                type = role == "assistant" ? "output_text" : "input_text",
                text = text
            });
        }

        if (imageUrls != null)
        {
            foreach (var imageUrl in imageUrls)
            {
                if (string.IsNullOrWhiteSpace(imageUrl))
                {
                    continue;
                }

                content.Add(new ChatRequestContent
                {
                    type = "input_image",
                    image_url = imageUrl
                });
            }
        }

        if (content.Count == 0)
        {
            return this;
        }

        m_request.input.Add(new ChatRequestInput
        {
            type = "message",
            role = role,
            content = content
        });

        return this;
    }

    public ChatRequestBuilder ConfigureTools(
        bool thinking,
        bool webSearch,
        bool fileSearch,
        List<string> vectorStoreIds)
    {
        List<ChatRequestTool> tools = new List<ChatRequestTool>();

        m_request.reasoning = thinking ? new ChatRequestReasoning { effort = "medium" } : null;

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

        m_request.tools = tools.Count > 0 ? tools : null;

        return this;
    }
}
