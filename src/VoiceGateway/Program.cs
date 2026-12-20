using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using VoiceGateway;
using VoiceGateway.Abstractions;
using VoiceGateway.Hubs;
using VoiceGateway.Models;
using VoiceGateway.Providers.Acs;
using VoiceGateway.Providers.Twilio;
using VoiceGateway.Services;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// Options binding
// ---------------------------------------------------------------------------
// Secrets are supplied via environment variables (Kubernetes secrets) mapped
// onto the 'Azure', 'Acs', 'Twilio' and 'Telephony' configuration sections.
// appsettings.json holds empty placeholders only.
builder.Services.Configure<AzureOptions>(builder.Configuration.GetSection("Azure"));
builder.Services.Configure<AcsOptions>(builder.Configuration.GetSection("Acs"));
builder.Services.Configure<TwilioOptions>(builder.Configuration.GetSection("Twilio"));
builder.Services.Configure<TelephonyOptions>(builder.Configuration.GetSection("Telephony"));
builder.Services.Configure<ControlApiOptions>(builder.Configuration.GetSection("ControlApi"));

// ---------------------------------------------------------------------------
// Telephony provider selection
// ---------------------------------------------------------------------------
// The active ITelephonyProvider is chosen from TelephonyOptions.Provider
// ('acs' | 'twilio' | 'tpe'); unknown values fail fast at startup with an
// InvalidOperationException. Selection logic lives in TelephonyProviderFactory
// so it is unit-testable without booting the web host.
//
// The Twilio provider is also registered as a concrete singleton because the
// Twilio media controller needs the same instance the factory hands out.
builder.Services.AddSingleton<TwilioTelephonyProvider>(sp =>
    new TwilioTelephonyProvider(
        sp.GetRequiredService<IOptions<TwilioOptions>>(),
        sp.GetRequiredService<IHttpClientFactory>(),
        sp.GetRequiredService<ILogger<TwilioTelephonyProvider>>()));

builder.Services.AddSingleton<ITelephonyProvider>(sp =>
{
    var options = sp.GetRequiredService<IOptions<TelephonyOptions>>().Value;
    return TelephonyProviderFactory.Create(options.Provider, sp);
});

// ---------------------------------------------------------------------------
// Application services
// ---------------------------------------------------------------------------
builder.Services.AddSignalR();
builder.Services.AddControllers();
builder.Services.AddHealthChecks();

// OpenAPI document generation (.NET 10 built-in). Served at /openapi/v1.json
// so the control API can be consumed by tooling (e.g. Open WebUI tool import).
// The transformer adds a bearer security scheme so consumers know the control
// API expects 'Authorization: Bearer <key>'.
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
});

// Azure-backed services: streaming STT/TTS (Azure AI Speech SDK) and
// streaming chat completions (Azure OpenAI REST/SSE).
builder.Services.AddSingleton<ISpeechService, AzureSpeechService>();
builder.Services.AddSingleton<ILlmService, AzureOpenAIService>();
builder.Services.AddSingleton<ICallSession, CallSession>();

// Provider-agnostic call wiring: subscribes to ITelephonyProvider events and
// drives the STT -> LLM -> TTS pipeline. Registered as a singleton so the
// event subscriptions are established once at startup.
builder.Services.AddSingleton<CallOrchestrator>();

// HttpClient factory for outbound calls (Twilio REST, Azure OpenAI).
builder.Services.AddHttpClient();

// Twilio Media Streams WebSocket support: keep long-lived call connections
// alive through NAT/proxies. KeepAliveTimeout is a property on
// KestrelServerLimits (not KestrelServerOptions), reached via the
// 'Kestrel:Limits' configuration section.
builder.Services.Configure<KestrelServerOptions>(options =>
{
    options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(5);
});

var app = builder.Build();

app.UseWebSockets();

// ---------------------------------------------------------------------------
// Endpoint mapping
// ---------------------------------------------------------------------------
app.MapControllers();               // AcsEventsController, TwimlController, TwilioMediaController, CallsController
app.MapHub<CallHub>("/callhub");    // SignalR hub for call audio streaming
app.MapHealthChecks("/healthz");    // Liveness probe for Kubernetes

// OpenAPI document (the control API surface). Served at /openapi/v1.json.
app.MapOpenApi();

// Twilio Media Streams WebSocket endpoint. Twilio connects here when the
// TwiML <Connect><Stream> executes. Both '/twilio/media' (the path derived
// from TwilioOptions.MediaStreamUrl) and '/api/twilio/media' are mapped so
// either configured URL works.
void MapTwilioMediaStream(string path) =>
    app.MapGet(path, async (HttpContext context) =>
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync(
                "This endpoint requires a WebSocket connection (Twilio Media Streams).");
            return;
        }

        var provider = context.RequestServices.GetRequiredService<TwilioTelephonyProvider>();
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("TwilioMediaStream");

        // One-time media-stream token + callSid from the query string. The
        // token authenticates this connection (Twilio sends no auth on Media
        // Streams); HandleMediaStreamAsync validates and consumes it before
        // accepting the stream.
        var callSid = context.Request.Query["callSid"].FirstOrDefault();
        var token = context.Request.Query["token"].FirstOrDefault();

        // Validate BEFORE accepting the WebSocket so unauthorized connections
        // are rejected at the handshake, not after upgrade.
        if (!provider.ValidateMediaToken(callSid ?? string.Empty, token))
        {
            logger.LogWarning(
                "Rejected Twilio Media Streams WebSocket: invalid token for call {CallSid}.",
                callSid ?? "unknown");
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsync("Unauthorized media stream.");
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        logger.LogInformation(
            "Twilio Media Streams WebSocket accepted{CallSid}.",
            callSid is null ? "" : $" for call {callSid}");

        // Token already validated/consumed above; HandleMediaStreamAsync
        // assumes the connection is authorized.
        await provider.HandleMediaStreamAsync(socket, callSid, context.RequestAborted);
    });

MapTwilioMediaStream("/twilio/media");
MapTwilioMediaStream("/api/twilio/media");

app.Run();
