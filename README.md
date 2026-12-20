# Voice Gateway

ASP.NET Core (.NET 10) gateway that bridges phone calls to a real-time voice
AI: streaming speech-to-text, an LLM, and streaming text-to-speech.

The active telephony provider is **Twilio Media Streams**; the code is built
around an `ITelephonyProvider` abstraction so other providers (Azure
Communication Services, Twilio Programmable Voice) can be swapped in later.

## How it works

```
phone call
   │  Twilio places the call, fetches TwiML from the gateway
   ▼
/api/twiml/voice  ──►  TwiML <Connect><Stream url="wss://.../api/twilio/media">
   │  Twilio dials the WebSocket (authenticated with a one-time token)
   ▼
Media Streams WebSocket  ◄── bidirectional mu-law 8 kHz audio ──►  Twilio
   │  transcoded to canonical PCM16 16 kHz
   ▼
CallOrchestrator:  STT (Azure Speech) → LLM (Azure OpenAI) → TTS (Azure Speech)
```

- **Inbound audio:** Twilio → WebSocket → `TwilioMediaStreamHandler` → STT
- **Outbound audio:** TTS → `SendAudioAsync` → WebSocket (base64 mu-law) → Twilio
- Audio is transcoded at the Twilio boundary only (`MulawConverter`);
  everything internal is 16 kHz PCM16 mono.

## Security

- **TwiML webhook** (`POST /api/twiml/voice`): validates Twilio's
  `X-Twilio-Signature` header (HMAC-SHA1 keyed with the Auth Token,
  constant-time). Invalid/missing signature → 403.
- **Media Streams WebSocket** (`/api/twilio/media`): Twilio sends no auth on
  Media Streams, so the gateway issues a **one-time token** per call, embeds
  it in the Stream URL, and validates + consumes it before accepting the
  WebSocket upgrade. Mismatch → 401.

## Layout

```
src/VoiceGateway/
  Program.cs                  # Hosting: controllers, WebSocket endpoint, /healthz
  Abstractions/               # ITelephonyProvider + factory
  Providers/Twilio/           # Twilio provider, media stream handler, mu-law codec,
                              #   signature validator, options
  Providers/Acs/, Providers/Tpe/  # stubs for future providers
  Controllers/                # TwimlController, TwilioMediaController
  Services/                   # AzureSpeechService, AzureOpenAIService,
                              #   CallOrchestrator, CallSession
  Hubs/CallHub.cs             # SignalR hub (call audio streaming)
tests/VoiceGateway.Tests/     # xUnit tests (codec, TwiML, signature, token, DI)
deploy/                       # Secret template + deployment guide
Dockerfile                    # Multi-stage build, listens on :8080
.github/workflows/publish.yml # Tests gate the image build; publishes to ghcr.io
```

## Configuration

All configuration lives in the `Azure`, `Twilio`, and `Telephony` sections.
**No secrets are committed** — `appsettings.json` contains empty placeholders
only. In Kubernetes, secrets are injected via environment variables
(double-underscore notation), e.g.:

| Setting | Env var |
| --- | --- |
| `Telephony:Provider` | `Telephony__Provider` (`twilio`) |
| `Azure:SpeechKey` | `Azure__SpeechKey` *(secret)* |
| `Azure:SpeechRegion` | `Azure__SpeechRegion` |
| `Azure:OpenAIEndpoint` | `Azure__OpenAIEndpoint` |
| `Azure:OpenAIKey` | `Azure__OpenAIKey` *(secret)* |
| `Azure:OpenAIDeployment` | `Azure__OpenAIDeployment` |
| `Twilio:AccountSid` | `Twilio__AccountSid` *(secret)* |
| `Twilio:AuthToken` | `Twilio__AuthToken` *(secret)* |
| `Twilio:PhoneNumber` | `Twilio__PhoneNumber` |
| `Twilio:PublicBaseUrl` | `Twilio__PublicBaseUrl` |

See `deploy/secret.yaml.template` for a ready-made Kubernetes Secret.

Kestrel listens on `http://+:8080`. The service exposes:

- `GET /healthz` — liveness probe
- `POST /api/twiml/voice` — TwiML webhook (signature-validated)
- `GET /api/twilio/media` — Media Streams WebSocket (one-time-token auth)
- `/callhub` — SignalR hub (methods: `ReceiveAudio`, `PlayAudio`, `EndCall`)

## Local development

```bash
dotnet run --project src/VoiceGateway
dotnet test
```

## Container image

`.github/workflows/publish.yml` runs the test suite first; the image is
published to `ghcr.io/<owner>/voice-gateway` only if tests pass (on push to
`main` and `v*` tags).

```bash
docker build -t voice-gateway .
docker run -p 8080:8080 voice-gateway
```

## Implementation notes

- LLM calls use `max_completion_tokens` (NOT the legacy `max_tokens`) against
  the Azure OpenAI chat completions endpoint (`api-version=2024-10-21`).
- Speech uses the Azure AI Speech SDK (streaming `SpeechRecognizer` +
  `SpeechSynthesizer`).
- `MulawConverter` does simple 2:1 decimation (no low-pass filter); fine for
  voice, flagged for review if fidelity matters.
- TTS currently waits for the full LLM response before synthesizing
  (sentence-level streaming is a TODO).
- The gateway must be reachable by Twilio over HTTPS/WSS — see
  `deploy/README.md` for reverse-proxy requirements (WebSocket timeouts,
  buffering, `X-Forwarded-*` headers).
- `POST /api/calls` accepts an optional `prompt` field: a caller-supplied
  system prompt for that call. It REPLACES the built-in voice-assistant
  system prompt (it does not combine with it); omit it (or send null) to use
  the default. Capped at 8000 characters.
