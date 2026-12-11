using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Includis.Application;
using Includis.Core.Domain;

namespace Includis.Infrastructure;

/// <summary>Gemeinsamer HTTP-Client für alle Versandwege (einmal je Prozess, wie empfohlen).</summary>
public sealed class NotifyHttp(HttpClient client)
{
    public HttpClient Client { get; } = client;
}

/// <summary>Gemeinsame Basis für Versandwege über HTTP. Wirft bei Fehlern mit der Antwort des Dienstes.</summary>
public abstract class HttpTransport(NotifyHttp http) : INotificationTransport
{
    public abstract NotificationChannelKind Kind { get; }

    public abstract Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken);

    protected async Task PostAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await http.Client.SendAsync(request, timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new IncludisException($"{(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(body, 300)}");
        }
    }

    protected static string Require(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw new IncludisException($"{what} fehlt im Versandweg.") : value.Trim();

    protected static string Text(Notification n, int max = 1000) => Truncate($"{n.Subject}\n{n.Body}", max);

    protected static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    protected static AuthenticationHeaderValue Basic(string userColonSecret) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(userColonSecret)));
}

/// <summary>
/// SMS über ein HTTP-Gateway. Erkennt Twilio und sipgate an der Adresse; sonst allgemeines JSON
/// <c>{ "to", "from", "text" }</c> mit Bearer-Token. Enthält die URL Platzhalter {to} und {text},
/// wird per GET gesendet (viele deutsche Gateways).
/// </summary>
public sealed class SmsTransport(NotifyHttp http) : HttpTransport(http)
{
    public override NotificationChannelKind Kind => NotificationChannelKind.Sms;

    public override Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken)
    {
        var url = Require(channel.Url, "Gateway-Adresse");
        var text = Text(notification, 459); // drei SMS-Teile
        HttpRequestMessage request;
        if (url.Contains("{text}", StringComparison.Ordinal))
        {
            request = new HttpRequestMessage(HttpMethod.Get, url
                .Replace("{to}", Uri.EscapeDataString(address), StringComparison.Ordinal)
                .Replace("{from}", Uri.EscapeDataString(channel.Sender ?? string.Empty), StringComparison.Ordinal)
                .Replace("{text}", Uri.EscapeDataString(text), StringComparison.Ordinal));
        }
        else if (url.Contains("api.twilio.com", StringComparison.OrdinalIgnoreCase))
        {
            // Token = "AccountSid:AuthToken", URL = https://api.twilio.com/2010-04-01/Accounts/{sid}/Messages.json
            request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["To"] = address, ["From"] = Require(channel.Sender, "Absender"), ["Body"] = text }),
            };
            request.Headers.Authorization = Basic(Require(channel.Token, "Zugangsdaten"));
        }
        else if (url.Contains("api.sipgate.com", StringComparison.OrdinalIgnoreCase))
        {
            // Token = "TokenId:Token", Absender = SMS-Id (z. B. s0)
            request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new { smsId = channel.Sender ?? "s0", recipient = address, message = text }),
            };
            request.Headers.Authorization = Basic(Require(channel.Token, "Zugangsdaten"));
        }
        else
        {
            request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { to = address, from = channel.Sender, text }) };
            if (!string.IsNullOrWhiteSpace(channel.Token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", channel.Token);
            }
        }

        return PostAsync(request, cancellationToken);
    }
}

/// <summary>
/// WhatsApp Business Cloud API (Meta). URL = Telefonnummern-Id, Token = dauerhaftes Zugriffstoken.
/// Mit Vorlagenname im Absender wird eine freigegebene Vorlage mit zwei Textparametern (Betreff, Text) gesendet –
/// nötig, weil Firmen Nachrichten außerhalb eines 24-Stunden-Gesprächs nur als Vorlage schicken dürfen.
/// </summary>
public sealed class WhatsAppTransport(NotifyHttp http) : HttpTransport(http)
{
    public override NotificationChannelKind Kind => NotificationChannelKind.WhatsApp;

    public override Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken)
    {
        var phoneId = Require(channel.Url, "Telefonnummern-Id");
        var url = phoneId.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? phoneId : $"https://graph.facebook.com/v21.0/{phoneId}/messages";
        var to = address.Replace("+", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
        object payload = string.IsNullOrWhiteSpace(channel.Sender)
            ? new { messaging_product = "whatsapp", to, type = "text", text = new { body = Text(notification, 4000) } }
            : new
            {
                messaging_product = "whatsapp",
                to,
                type = "template",
                template = new
                {
                    name = channel.Sender,
                    language = new { code = "de" },
                    components = new[]
                    {
                        new { type = "body", parameters = new[] { new { type = "text", text = Truncate(notification.Subject, 200) }, new { type = "text", text = Truncate(notification.Body, 800) } } },
                    },
                },
            };
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Require(channel.Token, "Zugriffstoken"));
        return PostAsync(request, cancellationToken);
    }
}

/// <summary>Microsoft Teams über einen Workflow-Webhook: Adaptive Card mit Betreff und Text.</summary>
public sealed class TeamsTransport(NotifyHttp http) : HttpTransport(http)
{
    public override NotificationChannelKind Kind => NotificationChannelKind.Teams;

    public override Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken)
    {
        var url = string.IsNullOrWhiteSpace(address) || !address.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? Require(channel.Url, "Webhook-Adresse") : address;
        var card = new JsonObject
        {
            ["type"] = "message",
            ["attachments"] = new JsonArray(new JsonObject
            {
                ["contentType"] = "application/vnd.microsoft.card.adaptive",
                ["content"] = new JsonObject
                {
                    ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
                    ["type"] = "AdaptiveCard",
                    ["version"] = "1.4",
                    ["body"] = new JsonArray(
                        new JsonObject { ["type"] = "TextBlock", ["weight"] = "Bolder", ["size"] = "Medium", ["text"] = notification.Subject, ["wrap"] = true },
                        new JsonObject { ["type"] = "TextBlock", ["text"] = notification.Body, ["wrap"] = true }),
                },
            }),
        };
        return PostAsync(new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(card.ToJsonString(), Encoding.UTF8, "application/json") }, cancellationToken);
    }
}

/// <summary>Telegram-Bot: Token = Bot-Token, Adresse = Chat-Id.</summary>
public sealed class TelegramTransport(NotifyHttp http) : HttpTransport(http)
{
    public override NotificationChannelKind Kind => NotificationChannelKind.Telegram;

    public override Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken)
    {
        var baseUrl = string.IsNullOrWhiteSpace(channel.Url) ? "https://api.telegram.org" : channel.Url.TrimEnd('/');
        var url = $"{baseUrl}/bot{Require(channel.Token, "Bot-Token")}/sendMessage";
        return PostAsync(new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { chat_id = address, text = Text(notification, 4000) }) }, cancellationToken);
    }
}

/// <summary>Push aufs Handy über ntfy: URL = Server (Standard ntfy.sh), Adresse = Thema.</summary>
public sealed class PushTransport(NotifyHttp http) : HttpTransport(http)
{
    public override NotificationChannelKind Kind => NotificationChannelKind.Push;

    public override Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken)
    {
        var server = string.IsNullOrWhiteSpace(channel.Url) ? "https://ntfy.sh" : channel.Url.TrimEnd('/');
        var request = new HttpRequestMessage(HttpMethod.Post, $"{server}/{Uri.EscapeDataString(address.Trim())}")
        {
            Content = new StringContent(Truncate(notification.Body, 4000), Encoding.UTF8, "text/plain"),
        };
        request.Headers.Add("Title", Truncate(notification.Subject, 200));
        request.Headers.Add("Priority", notification.Event is NotificationEvent.UnbookedDowntime or NotificationEvent.ProcessLimit or NotificationEvent.ToolLifeExceeded ? "high" : "default");
        request.Headers.Add("Tags", "factory");
        if (!string.IsNullOrWhiteSpace(channel.Token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", channel.Token);
        }

        return PostAsync(request, cancellationToken);
    }
}

/// <summary>
/// Beliebiger HTTP-Endpunkt: JSON mit Anlass, Maschine, Betreff, Text, Zeit und Adresse. Für Andon-Leuchten,
/// Rufanlagen (DECT/ESPA über Gateway), Leitsysteme, Slack oder eigene Logik.
/// </summary>
public sealed class WebhookTransport(NotifyHttp http, IncludisData data) : HttpTransport(http)
{
    public override NotificationChannelKind Kind => NotificationChannelKind.Webhook;

    public override Task SendAsync(NotificationChannel channel, string address, Notification notification, CancellationToken cancellationToken)
    {
        var url = address.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? address : Require(channel.Url, "Adresse");
        var machine = notification.MachineId is { } id ? data.Machines.Get(id) : null;
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new
            {
                @event = notification.Event.ToString(),
                machine = machine?.Number,
                machineName = machine?.Name,
                subject = notification.Subject,
                body = notification.Body,
                text = $"{notification.Subject}: {notification.Body}",
                address,
                timestamp = DateTimeOffset.UtcNow,
            }),
        };
        if (!string.IsNullOrWhiteSpace(channel.Token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", channel.Token);
        }

        return PostAsync(request, cancellationToken);
    }
}
