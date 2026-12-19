# Voice Gateway — Deployment Guide (Public Cluster)

This deploys the voice gateway to the **public cluster** (`servarr` namespace),
fronted by **bunkerweb** for TLS + WebSocket proxying.

## Why public cluster

Twilio Media Streams requires Twilio to connect *to* your gateway (the
`<Connect><Stream>` TwiML verb makes Twilio the WebSocket client). A cluster
with no inbound path can't serve that. The public cluster + bunkerweb gives
Twilio a reachable `https://`/`wss://` endpoint without exposing the gateway
pod directly.

## Pieces

| File | Purpose |
|------|---------|
| `secret.yaml.template` | K8s Secret with Azure + Twilio credentials (fill in, rename to `secret.yaml`, apply) |
| `values.yaml` | Helm values for the gateway (ClusterIP service, health probes, env config) |
| `bunkerweb-vhost.md` | bunkerweb vhost config (TLS, WebSocket proxy, raised timeouts) |

## Steps

### 1. Build & push the image

Push to GitHub — the Actions workflow (`.github/workflows/publish.yml`)
builds and publishes to `ghcr.io/hoids-wit/voice-gateway:latest`.

```
git add -A && git commit -m "voice gateway" && git push
```

Watch the Actions run; confirm the image appears in the repo's Packages.

### 2. Create the secret

```
cp deploy/secret.yaml.template deploy/secret.yaml
# Edit deploy/secret.yaml — fill in the <FILL-IN> values
kubectl apply -f deploy/secret.yaml -n servarr
```

`secret.yaml` is gitignored — never commit it.

### 3. Deploy the gateway

If your cluster-files repo uses the shared `common` chart:

```
helm upgrade --install voice-gateway ./charts/common \
  -f deploy/values.yaml -n servarr
```

Or merge the `voice-gateway` app entry from `values.yaml` into your existing
cluster-files `values.yaml` and deploy as usual.

Verify:
```
kubectl get pods -n servarr -l app=voice-gateway
kubectl logs -n servarr deploy/voice-gateway --tail=50
```

### 4. Configure bunkerweb

Follow `bunkerweb-vhost.md`:
- Add vhost `voice-gateway.petecca.com` (HTTPS, ACME cert)
- Proxy `/` -> `http://voice-gateway.servarr.svc.cluster.local:8080`
- **Raise `proxy_read_timeout` to 300s** for the `/api/twilio/media` WebSocket
- Disable buffering on the media location

### 5. Point Twilio at the gateway

In the gateway code, the TwiML URL is `{PublicBaseUrl}/api/twiml/voice` and the
Media Stream URL is derived as `wss://{host}/api/twilio/media`. Both are driven
by `Twilio__PublicBaseUrl` in the secret/values — no separate Twilio console
config needed (the gateway sets the URL when it starts each call).

### 6. Test

Trigger a call (once the Open WebUI function is wired, or via the Twilio REST
API directly). Confirm:
- Call connects
- Audio streams both ways
- Transcript appears
- Call ends cleanly

## Troubleshooting

| Symptom | Likely cause |
|---------|--------------|
| Call connects then drops instantly | bunkerweb `proxy_read_timeout` too low (default 60s) — raise it |
| No audio, one-way | WebSocket buffering — set `proxy_buffering off` on media location |
| Twilio can't reach gateway | DNS for `voice-gateway.petecca.com` not pointing at bunkerweb, or firewall |
| 500 from /api/twiml/voice | `Twilio__PublicBaseUrl` or `MediaStreamUrl` empty in secret |
| STT/TTS errors | Azure Speech key/region wrong in secret |
