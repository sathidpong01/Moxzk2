using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moxzk.Desktop.Editing;

namespace Moxzk.Smoke;

internal static class CloudFixture
{
    public static HttpResponseMessage TextReply(string text)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) };
        response.Headers.Add("X-Moxzk-Text-Fixture", "1");
        return response;
    }

    public static JsonElement[] Frames(string body)
    {
        using var request = JsonDocument.Parse(body);
        var input = request.RootElement.GetProperty("input");
        using var source = JsonDocument.Parse(input.ValueKind == JsonValueKind.String ? input.GetString()! : input[0].GetProperty("text").GetString()!);
        return source.RootElement.GetProperty("frames").EnumerateArray().Select(f => f.Clone()).ToArray();
    }

    public static JsonElement? Automatic(string body)
    {
        using var request = JsonDocument.Parse(body);
        var input = request.RootElement.GetProperty("input");
        using var source = JsonDocument.Parse(input.ValueKind == JsonValueKind.String ? input.GetString()! : input[0].GetProperty("text").GetString()!);
        return source.RootElement.TryGetProperty("automatic", out var automatic) && automatic.ValueKind == JsonValueKind.Object
            ? automatic.Clone()
            : null;
    }

    public static StoryContext Owner(string body)
    {
        using var request = JsonDocument.Parse(body);
        var system = request.RootElement.GetProperty("system_instruction").GetString()!;
        var notes = "";
        var glossary = "";
        const string marker = "Owner reference JSON:\n";
        var markerIndex = system.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex >= 0)
        {
            var start = markerIndex + marker.Length;
            var end = system.IndexOf('\n', start);
            if (end < 0) end = system.Length;
            using var owner = JsonDocument.Parse(system[start..end]);
            if (owner.RootElement.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.String) notes = n.GetString()!;
            if (owner.RootElement.TryGetProperty("glossary", out var g) && g.ValueKind == JsonValueKind.String) glossary = g.GetString()!;
        }
        return new(notes, glossary) { Accumulate = !system.Contains("Do not create or update memory.", StringComparison.Ordinal) };
    }

    public static async Task<HttpResponseMessage> AdaptAsync(HttpRequestMessage request, HttpResponseMessage response)
    {
        if (!response.Headers.Contains("X-Moxzk-Text-Fixture")) return response;
        var text = await response.Content.ReadAsStringAsync(); response.Dispose();
        return Reply(await request.Content!.ReadAsStringAsync(), _ => text);
    }

    public static HttpResponseMessage Reply(string body, Func<string, string> translate, string summary = "Established events", string? term = null)
    {
        var frames = Frames(body);
        var result = new
        {
            translations = frames.Where(f => f.GetProperty("translate").GetBoolean()).Select(f => new
                { id = f.GetProperty("id").GetString(), text = translate(f.GetProperty("source").GetString()!) }),
            memory = new { summary, terms = term is null ? Array.Empty<object>() : new object[] { new { source = term, translation = "โรบิน" } } }
        };
        return Raw(JsonSerializer.Serialize(result));
    }

    public static HttpResponseMessage Raw(string content) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(new { status = "completed", steps = new[] { new { type = "model_output", content = new[] { new { type = "text", text = content } } } } })) };

    public static string Output(JsonElement interaction) => interaction.GetProperty("steps")[0].GetProperty("content")[0].GetProperty("text").GetString()!;

    public static HttpResponseMessage Models(params string[] names) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(new { models = names.Select(name => new { name = "models/" + name, supportedGenerationMethods = new[] { "generateContent" } }) })) };
}
