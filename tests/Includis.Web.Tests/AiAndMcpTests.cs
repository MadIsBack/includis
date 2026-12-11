using System.Text.Json.Nodes;
using Includis.Application;
using Includis.Infrastructure;
using Includis.Web.Ai;
using Includis.Web.Api;
using Microsoft.Extensions.DependencyInjection;

namespace Includis.Web.Tests;

public class AiAndMcpTests
{
    private static IServiceProvider Services()
    {
        var data = IncludisDataFactory.InMemory();
        Seed.EnsureBaseData(data, "x", demo: true);
        return new ServiceCollection().AddSingleton(data).AddSingleton<GroupService>().AddSingleton(TimeProvider.System).BuildServiceProvider();
    }

    [Fact]
    public void Schreibwerkzeuge_erscheinen_nur_mit_Freigabe()
    {
        var read = McpTools.Definitions().Select(t => t!["name"]!.GetValue<string>()).ToList();
        var write = McpTools.Definitions(true).Select(t => t!["name"]!.GetValue<string>()).ToList();

        Assert.DoesNotContain("book_scrap", read);
        Assert.Contains("book_scrap", write);
        Assert.Equal(read.Count + 4, write.Count);
        Assert.Equal(write.Count, McpTools.Definitions(true).Count);
    }

    [Fact]
    public void Schreiben_ohne_Recht_wird_abgelehnt()
    {
        var args = new JsonObject { ["machine"] = "M01", ["title"] = "x", ["confirm"] = true };
        Assert.Throws<IncludisException>(() => McpTools.Call("create_task", args, Services(), canWrite: false));
    }

    [Fact]
    public async Task Assistent_ruft_Werkzeug_und_antwortet()
    {
        var fake = new FakeClient();
        var history = new JsonArray();

        var answer = await new AiAssistant(fake, Services()).AskAsync(history, "Welche Maschinen gibt es?", CancellationToken.None);

        Assert.Equal("Es gibt M01 und M02.", answer.Text);
        Assert.Equal(["list_machines"], answer.ToolsUsed);
        Assert.Equal(4, history.Count);
        Assert.Contains("M01", fake.LastToolResult);
    }

    [Fact]
    public async Task Verlauf_bleibt_nach_Fehler_gueltig()
    {
        var fake = new FakeClient();
        var assistant = new AiAssistant(fake, Services());
        var history = new JsonArray();
        await assistant.AskAsync(history, "Welche Maschinen gibt es?", CancellationToken.None);

        fake.Fail = true;
        await Assert.ThrowsAsync<IncludisException>(() => assistant.AskAsync(history, "Noch was?", CancellationToken.None));

        Assert.Equal(4, history.Count);
    }

    private sealed class FakeClient : IAiClient
    {
        private int _calls;

        public bool IsConfigured => true;

        public bool Fail { get; set; }

        public string? LastToolResult { get; private set; }

        public Task<JsonObject> SendAsync(string system, JsonArray messages, JsonArray tools, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new IncludisException("Dienst nicht erreichbar");
            }

            if (++_calls == 1)
            {
                return Task.FromResult(new JsonObject
                {
                    ["stop_reason"] = "tool_use",
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "t1", ["name"] = "list_machines", ["input"] = new JsonObject() }),
                });
            }

            LastToolResult = messages[^1]!["content"]![0]!["content"]!.GetValue<string>();
            return Task.FromResult(new JsonObject
            {
                ["stop_reason"] = "end_turn",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Es gibt M01 und M02." }),
            });
        }
    }
}
