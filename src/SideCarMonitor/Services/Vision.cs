using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;

namespace SideCarMonitor.Services;

/// <summary>
/// Looks at pictures for the assistant: a photo shared to chat, a screenshot, a camera snapshot. Sends the image to the
/// Foundry project's Responses API (same endpoint and Entra auth as <see cref="WebSearch"/>) with the assistant's model
/// (model-router, which routes image input to a vision-capable model) and returns what it sees, any readable text, and
/// the answer to a question about it. The sandboxed agent never gets the bytes: it gets this text (and can ask again
/// about the same image with look_at_image).
/// </summary>
public sealed class Vision(Uri projectEndpoint, string model, TokenCredential credential)
{
    private static readonly string[] Scopes = ["https://ai.azure.com/.default"];
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(120) };
    private AccessToken _token;

    public static Vision? Create(Models.AssistantSettings a, TokenCredential credential)
    {
        if (string.IsNullOrWhiteSpace(a.FoundryProject) || !Uri.TryCreate(a.FoundryBaseUrl, UriKind.Absolute, out var u)) return null;
        var host = u.Host.Replace(".openai.azure.com", ".services.ai.azure.com").Replace(".cognitiveservices.azure.com", ".services.ai.azure.com");
        return new Vision(new Uri($"https://{host}/api/projects/{a.FoundryProject}/"), a.Model, credential);
    }

    /// <summary>Describes a JPEG/PNG and answers <paramref name="question"/> (or gives a general description).</summary>
    public async Task<string> LookAsync(byte[] image, string mime, string? question, CancellationToken ct = default)
    {
        var ask = string.IsNullOrWhiteSpace(question)
            ? "Describe this image for someone who can't see it: what it is, the important details, and any readable text " +
              "(quote it). If it's a document, receipt, ticket, invite or screenshot, pull out the key facts (names, dates, " +
              "times, amounts, places, codes). Be concise."
            : $"Answer this about the image, concisely and only from what you can see (say if you can't tell): {question}\n" +
              "Then add one line listing any readable text that matters.";
        return await PromptAsync(image, mime, ask, ct);
    }

    /// <summary>Sends the picture with exactly <paramref name="ask"/> (e.g. the camera event describer's prompt) and returns the reply.</summary>
    public async Task<string> PromptAsync(byte[] image, string mime, string ask, CancellationToken ct = default)
    {
        if (_token.ExpiresOn < DateTimeOffset.UtcNow.AddMinutes(5))
            _token = await credential.GetTokenAsync(new TokenRequestContext(Scopes), ct);
        var body = new JsonObject
        {
            ["model"] = model,
            ["input"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(
                    new JsonObject { ["type"] = "input_text", ["text"] = ask },
                    new JsonObject { ["type"] = "input_image", ["image_url"] = $"data:{mime};base64,{Convert.ToBase64String(image)}" }),
            }),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(projectEndpoint, "openai/v1/responses"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token.Token);
        using var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = JsonNode.Parse(text.StartsWith('{') ? text : "{}")?["error"];
            throw new InvalidOperationException($"Looking at the image failed ({(int)res.StatusCode}): {err?["message"] ?? text[..Math.Min(200, text.Length)]}");
        }
        var json = JsonNode.Parse(text);
        var message = (json?["output"]?.AsArray() ?? []).FirstOrDefault(o => o?["type"]?.GetValue<string>() == "message");
        return string.Concat((message?["content"]?.AsArray() ?? []).Select(c => c?["text"]?.GetValue<string>() ?? "")).Trim();
    }
}
