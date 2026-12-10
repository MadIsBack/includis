using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Includis.Application;
using Includis.Web.Api;
using Includis.Web.Setup;

namespace Includis.Web.Ai;

/// <summary>Schnittstelle zum Sprachmodell (austauschbar, für Tests ersetzbar).</summary>
public interface IAiClient
{
    bool IsConfigured { get; }

    Task<JsonObject> SendAsync(string system, JsonArray messages, JsonArray tools, CancellationToken cancellationToken);
}

/// <summary>Claude über die Messages-API von Anthropic (HTTP, ohne zusätzliche Bibliothek).</summary>
public sealed class AnthropicClient(HttpClient http, AiOptions options) : IAiClient
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.ApiKey);

    public async Task<JsonObject> SendAsync(string system, JsonArray messages, JsonArray tools, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(options.BaseUrl), "v1/messages"));
        request.Headers.Add("x-api-key", options.ApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Content = JsonContent.Create(new JsonObject
        {
            ["model"] = options.Model,
            ["max_tokens"] = options.MaxTokens,
            ["system"] = system,
            ["messages"] = messages.DeepClone(),
            ["tools"] = tools.DeepClone(),
        });

        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new IncludisException($"KI-Dienst antwortet mit {(int)response.StatusCode}: {body[..Math.Min(body.Length, 300)]}");
        }

        return JsonNode.Parse(body) as JsonObject ?? throw new IncludisException("Leere Antwort vom KI-Dienst.");
    }
}

/// <summary>Antwort des Assistenten mit den genutzten Abfragen.</summary>
public sealed record AiAnswer(string Text, IReadOnlyList<string> ToolsUsed);

/// <summary>
/// KI-Chat in der Oberfläche. Nutzt dieselben lesenden Abfragen wie der MCP-Server; Antworten beruhen
/// damit immer auf den Daten von INCLUDIS. Schreiben ist im Chat nicht möglich.
/// </summary>
public sealed class AiAssistant(IAiClient client, IServiceProvider services)
{
    private const int MaxRounds = 8;

    private const string SystemPrompt = """
        Du bist der Assistent im MES INCLUDIS 10.1 und beantwortest Fragen zur Produktion.
        Nutze für jede Zahl die bereitgestellten Werkzeuge; erfinde keine Werte. Wenn Daten fehlen, sag das.
        Begriffe und Formeln nach INCLUDIS: OEE = effektive Verfügbarkeit × Leistung × Qualität.
        Stillstände senken nur die Verfügbarkeit, nie die Leistung. Dauern in Stunden, Quoten als Anteil (0,85 = 85 %).
        Antworte knapp, in der Sprache der Frage, mit den wichtigsten Zahlen und, wenn sinnvoll, einer Empfehlung.
        """;

    public bool IsConfigured => client.IsConfigured;

    /// <summary>Stellt eine Frage. <paramref name="history"/> enthält den bisherigen Verlauf im Format der Messages-API und wird fortgeschrieben.</summary>
    public async Task<AiAnswer> AskAsync(JsonArray history, string question, CancellationToken ct)
    {
        if (!client.IsConfigured)
        {
            throw new IncludisException("Der KI-Assistent ist nicht eingerichtet (Includis:Ai:ApiKey in appsettings.json).");
        }

        var tools = new JsonArray([.. McpTools.Definitions().Select(t => (JsonNode)new JsonObject
        {
            ["name"] = t!["name"]!.DeepClone(),
            ["description"] = t["description"]!.DeepClone(),
            ["input_schema"] = t["inputSchema"]!.DeepClone(),
        })]);

        // Bei einem Fehler wird der Verlauf auf den Stand vor der Frage zurückgesetzt, damit er gültig bleibt.
        var mark = history.Count;
        try
        {
            return await AskCoreAsync(history, question, tools, ct);
        }
        catch
        {
            while (history.Count > mark)
            {
                history.RemoveAt(history.Count - 1);
            }

            throw;
        }
    }

    private async Task<AiAnswer> AskCoreAsync(JsonArray history, string question, JsonArray tools, CancellationToken ct)
    {
        history.Add(new JsonObject { ["role"] = "user", ["content"] = question });
        var used = new List<string>();

        for (var round = 0; round < MaxRounds; round++)
        {
            var response = await client.SendAsync(SystemPrompt, history, tools, ct);
            var content = response["content"] as JsonArray ?? [];
            history.Add(new JsonObject { ["role"] = "assistant", ["content"] = content.DeepClone() });

            if (response["stop_reason"]?.GetValue<string>() != "tool_use")
            {
                var text = string.Join("\n\n", content.Where(c => c?["type"]?.GetValue<string>() == "text").Select(c => c!["text"]!.GetValue<string>()));
                return new AiAnswer(text, used);
            }

            var results = new JsonArray();
            foreach (var call in content.Where(c => c?["type"]?.GetValue<string>() == "tool_use"))
            {
                var name = call!["name"]!.GetValue<string>();
                used.Add(name);
                string output;
                var isError = false;
                try
                {
                    output = McpEndpoint.Serialize(McpTools.Call(name, call["input"] as JsonObject ?? [], services, canWrite: false));
                }
                catch (Exception ex) when (ex is IncludisException or ArgumentException or FormatException)
                {
                    output = ex.Message;
                    isError = true;
                }

                results.Add(new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = call["id"]!.DeepClone(),
                    ["content"] = output,
                    ["is_error"] = isError,
                });
            }

            history.Add(new JsonObject { ["role"] = "user", ["content"] = results });
        }

        return new AiAnswer("Die Frage brauchte zu viele Abfragen. Bitte enger fassen, z. B. eine Maschine und einen Zeitraum nennen.", used);
    }
}
