# Voice Gateway

ASP.NET Core (.NET 10) gateway that bridges Azure Communication Services (ACS)
phone calls to Azure AI Speech (streaming STT/TTS) and GPT-6 Luna via Azure
OpenAI.

> **Status:** skeleton. All service implementations are stubs that throw
> `NotImplementedException`; see the TODO comments in `src/VoiceGateway/Services`.

## Layout

```
src/VoiceGateway/            # ASP.NET Core service
  Program.cs                 # Minimal hosting: SignalR, controllers, options, /healthz
  Hubs/CallHub.cs            # SignalR hub at /callhub (audio in/out, EndCall)
  Controllers/AcsEventsController.cs  # POST /api/acs/events (ACS callbacks)
  Services/                  # ISpeechService / ILlmService / ICallSession + stubs
  Models/                    # AzureOptions, AcsOptions, CallEvent
tests/VoiceGateway.Tests/    # xUnit test project
Dockerfile                   # Multi-stage build, listens on :8080
.github/workflows/publish.yml # Builds and pushes image to ghcr.io
```

## Configuration

All configuration lives in the `Azure` and `Acs` sections. **No secrets are
committed** — `appsettings.json` contains empty placeholders only. In
Kubernetes, secrets are injected via environment variables (double-underscore
notation), e.g.:

| Setting | Env var |
| --- | --- |
| `Azure:SpeechKey` | `Azure__SpeechKey` |
| `Azure:SpeechRegion` | `Azure__SpeechRegion` |
| `Azure:OpenAIEndpoint` | `Azure__OpenAIEndpoint` |
| `Azure:OpenAIDeployment` | `Azure__OpenAIDeployment` (default `gpt-6-luna`) |
| `Acs:ConnectionString` | `Acs__ConnectionString` |
| `Acs:PhoneNumber` | `Acs__PhoneNumber` |
| `Acs:CallbackUrl` | `Acs__CallbackUrl` |

Kestrel listens on `http://+:8080`. The service exposes:

- `GET /healthz` — liveness probe
- `POST /api/acs/events` — ACS event callbacks
- `/callhub` — SignalR hub (methods: `ReceiveAudio`, `PlayAudio`, `EndCall`)

## Local development

```bash
dotnet run --project src/VoiceGateway
dotnet test
```

## Container image

Pushes to `ghcr.io/<owner>/voice-gateway` on every push to `main` (tag
`latest`) and on `v*` tags (semver tags), via `.github/workflows/publish.yml`.

```bash
docker build -t voice-gateway .
docker run -p 8080:8080 voice-gateway
```

## Implementation notes

- LLM calls use `max_completion_tokens` (NOT the legacy `max_tokens`) against
  the Luna chat completions endpoint (`api-version=2024-10-21`).
- Speech endpoints: `https://<region>.stt.speech.microsoft.com` and
  `https://<region>.tts.speech.microsoft.com`, authenticated with the
  `Ocp-Apim-Subscription-Key` header.
- The target runtime is a Kubernetes pod behind a bunkerweb reverse proxy.
