# Voice Gateway — Deployment Guide

This deploys the voice gateway to a Kubernetes cluster reachable by Twilio
over HTTPS/WSS.

## Why the gateway must be publicly reachable

Twilio Media Streams requires Twilio to connect *to* your gateway: the
`<Connect><Stream>` TwiML verb makes Twilio the WebSocket client, which then
dials your `wss://` URL. A cluster with no inbound path cannot serve that.
You need *something* publicly reachable — either the gateway itself or a
reverse proxy in front of it. The gateway pod itself should stay on a
ClusterIP service and never be exposed directly.

## Pieces

| File | Purpose |
|------|---------|
| `secret.yaml.template` | Kubernetes Secret with Azure + Twilio credentials (fill in the `<FILL-IN>` values, rename to `secret.yaml`, apply) |

Everything else (Deployment, Service, ingress) is up to your cluster's
conventions — the only hard requirements are:

- The gateway listens on port **8080** (Kestrel, see `appsettings.json`)
- Health probes: `GET /healthz`
- Twilio must reach two paths over the public URL:
  - `POST /api/twiml/voice` — TwiML webhook (short request)
  - `GET /api/twilio/media` — Media Streams WebSocket (long-lived)

## Steps

### 1. Build & push the image

The GitHub Actions workflow (`.github/workflows/publish.yml`) builds and
publishes to `ghcr.io/<owner>/voice-gateway` when tests pass. Point your
deployment at that image.

### 2. Create the secret

```
cp deploy/secret.yaml.template deploy/secret.yaml
# Edit deploy/secret.yaml — fill in the <FILL-IN> values
kubectl apply -f deploy/secret.yaml
```

`secret.yaml` is gitignored — never commit it.

The gateway reads the secret via environment variables using the .NET
double-underscore convention (`Azure__SpeechKey`, `Twilio__AuthToken`, etc.).
Wire the secret into your Deployment with `envFrom` / `secretRef`.

### 3. Required configuration

| Env var | Example | Notes |
|---------|---------|-------|
| `Telephony__Provider` | `twilio` | Selects the telephony provider |
| `Azure__SpeechKey` | *(secret)* | Azure AI Speech key |
| `Azure__SpeechRegion` | `eastus` | Speech resource region |
| `Azure__OpenAIEndpoint` | `https://<resource>.openai.azure.com/` | Azure OpenAI endpoint |
| `Azure__OpenAIKey` | *(secret)* | Azure OpenAI key |
| `Azure__OpenAIDeployment` | `gpt-6-luna` | Your chat deployment name |
| `Twilio__AccountSid` | *(secret)* | Twilio Account SID |
| `Twilio__AuthToken` | *(secret)* | Twilio Auth Token |
| `Twilio__PhoneNumber` | `+15551234567` | Your Twilio number (E.164) |
| `Twilio__PublicBaseUrl` | `https://voice.example.com` | Public URL Twilio reaches |

### 4. Reverse proxy considerations

If you put the gateway behind a reverse proxy (nginx, Traefik, etc.):

- **Raise the WebSocket read timeout.** The default nginx
  `proxy_read_timeout` is 60s, which will kill an in-progress call.
  Media Streams connections are long-lived; raise it to cover your longest
  expected call (e.g. 300s).
- **Disable buffering** on the media WebSocket location
  (`proxy_buffering off`) so audio streams without latency.
- **Forward `X-Forwarded-Proto` / `X-Forwarded-Host`.** The gateway uses
  these to reconstruct the URL Twilio signed when validating the TwiML
  webhook signature.

### 5. Test

Trigger a call (via the Twilio REST API, or your own tooling). Confirm:

- Call connects
- Audio streams both ways
- Transcript appears
- Call ends cleanly

## Troubleshooting

| Symptom | Likely cause |
|---------|--------------|
| Call connects then drops instantly | Proxy `proxy_read_timeout` too low (default 60s) — raise it |
| No audio, one-way | WebSocket buffering — disable buffering on the media location |
| Twilio can't reach gateway | DNS not pointing at your proxy, or firewall |
| 403 from /api/twiml/voice | Signature validation failed — check `X-Forwarded-Proto`/`Host` forwarding, or a wrong Auth Token |
| 401 on the media WebSocket | One-time token mismatch — the call was not placed through this gateway instance |
| 500 from /api/twiml/voice | `Twilio:PublicBaseUrl` or `MediaStreamUrl` empty in the secret |
| STT/TTS errors | Azure Speech key/region wrong in the secret |
