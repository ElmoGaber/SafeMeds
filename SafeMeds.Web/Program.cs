using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient("SafeMedsApi", client =>
{
    client.BaseAddress = new Uri(
        builder.Configuration["SafeMedsApiUrl"] ?? "http://127.0.0.1:8000/");
    client.Timeout = TimeSpan.FromSeconds(45);
});

var app = builder.Build();
app.UseWebSockets();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Map("/ws", async (HttpContext context, IHttpClientFactory clients, ILogger<Program> logger) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var buffer = ArrayPool<byte>.Shared.Rent(4096);

    try
    {
        while (socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            ValueWebSocketReceiveResult result;

            do
            {
                result = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseOutputAsync(
                        socket.CloseStatus ?? WebSocketCloseStatus.NormalClosure,
                        socket.CloseStatusDescription,
                        CancellationToken.None);
                    return;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    await SendErrorAsync(socket, "الرجاء إرسال رسالة نصية.", context.RequestAborted);
                    return;
                }

                if (message.Length + result.Count > 16 * 1024)
                {
                    await socket.CloseAsync(
                        WebSocketCloseStatus.MessageTooBig,
                        "Message exceeds the 16 KB limit.",
                        CancellationToken.None);
                    return;
                }

                await message.WriteAsync(buffer.AsMemory(0, result.Count), context.RequestAborted);
            } while (!result.EndOfMessage);

            try
            {
                using var document = JsonDocument.Parse(message.ToArray());
                var root = document.RootElement;
                var userId = root.TryGetProperty("userId", out var userIdElement)
                    ? userIdElement.GetString()?.Trim()
                    : null;
                var query = root.TryGetProperty("message", out var messageElement)
                    ? messageElement.GetString()?.Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(query))
                {
                    await SendErrorAsync(socket, "اكتب سؤالك الأول عشان أقدر أساعدك.", context.RequestAborted);
                    continue;
                }

                if (userId.Length > 128 || query.Length > 4000)
                {
                    await SendErrorAsync(socket, "الرسالة أطول من المسموح.", context.RequestAborted);
                    continue;
                }

                var client = clients.CreateClient("SafeMedsApi");
                using var response = await client.PostAsJsonAsync(
                    "chat",
                    new { user_id = userId, query },
                    context.RequestAborted);

                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("SafeMeds API returned HTTP {StatusCode}", (int)response.StatusCode);
                    await SendErrorAsync(
                        socket,
                        "مش قادر أوصل لإجابة دلوقتي. جرّب تاني بعد شوية.",
                        context.RequestAborted);
                    continue;
                }

                var answer = await response.Content.ReadFromJsonAsync<ChatResponse>(
                    cancellationToken: context.RequestAborted);
                if (string.IsNullOrWhiteSpace(answer?.Answer))
                {
                    logger.LogWarning("SafeMeds API returned an empty chat response");
                    await SendErrorAsync(socket, "وصل رد غير مكتمل. جرّب تاني.", context.RequestAborted);
                    continue;
                }

                await SendJsonAsync(socket, new
                {
                    type = "answer",
                    answer = answer.Answer,
                    citations = answer.Citations
                }, context.RequestAborted);
            }
            catch (JsonException)
            {
                await SendErrorAsync(socket, "صيغة الرسالة غير صحيحة.", context.RequestAborted);
            }
            catch (HttpRequestException exception)
            {
                logger.LogError(exception, "Could not reach the SafeMeds API");
                await SendErrorAsync(
                    socket,
                    "خدمة المحادثة مش متاحة حاليًا. تأكد إن FastAPI شغّال.",
                    context.RequestAborted);
            }
        }
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        // The client disconnected while the request was in progress.
    }
    catch (WebSocketException exception)
    {
        logger.LogInformation(exception, "WebSocket connection closed unexpectedly");
    }
    finally
    {
        ArrayPool<byte>.Shared.Return(buffer);
    }
});

app.Run();

static Task SendErrorAsync(WebSocket socket, string message, CancellationToken cancellationToken) =>
    SendJsonAsync(socket, new { type = "error", message }, cancellationToken);

static async Task SendJsonAsync(WebSocket socket, object payload, CancellationToken cancellationToken)
{
    var json = JsonSerializer.SerializeToUtf8Bytes(payload);
    await socket.SendAsync(json.AsMemory(), WebSocketMessageType.Text, true, cancellationToken);
}

public sealed class ChatResponse
{
    [JsonPropertyName("answer")]
    public string? Answer { get; set; }

    [JsonPropertyName("citations")]
    public List<string> Citations { get; set; } = [];
}
