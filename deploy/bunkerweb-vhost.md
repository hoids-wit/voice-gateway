# Voice Gateway — bunkerweb vhost configuration
#
# Add this as a bunkerweb vhost so Twilio can reach the gateway over HTTPS/WSS.
# bunkerweb is nginx-based, so this is standard nginx location/proxy config
# expressed in bunkerweb's vhost settings.
#
# Two critical things for Media Streams:
#   1. WebSocket proxying (Upgrade/Connection headers) — bunkerweb/nginx does
#      this automatically for proxied locations, but verify.
#   2. Raised proxy timeouts — the DEFAULT nginx proxy_read_timeout is 60s,
#      which will KILL an in-progress call. Media Streams connections are
#      long-lived; raise the read/send timeout to cover the longest call.
#
# Apply via bunkerweb's UI or config, then reload.

# ---------------------------------------------------------------------------
# Vhost settings (bunkerweb UI: Vhosts -> Add, or bunkerweb.cfg)
# ---------------------------------------------------------------------------
# SERVER_NAME=voice-gateway.petecca.com
# SERVER_LISTEN_HTTPS=1
# (bunkerweb's built-in ACME/Let's Encrypt handles the TLS cert)
#
# Rate limiting: the gateway is only called by Twilio, so you can either
#   (a) leave a generous rate limit, or
#   (b) allowlist Twilio's egress IP ranges (see below) and drop the rest.
# RATE_LIMIT=60  # requests/min — generous for Twilio webhooks + media
#
# ---------------------------------------------------------------------------
# Upstream / proxy location (bunkerweb: Locations -> Add)
# ---------------------------------------------------------------------------
# PATH=/
# PROXY_PASS=http://voice-gateway.servarr.svc.cluster.local:8080
#
# The two locations that matter most:
#
#   /api/twiml/voice   <- Twilio fetches TwiML here (POST, short request)
#   /api/twilio/media  <- Twilio opens the Media Streams WebSocket here (long-lived)
#
# For the WebSocket location, ensure these are set (bunkerweb usually inherits
# them, but verify):
#
#   proxy_set_header Upgrade $http_upgrade;
#   proxy_set_header Connection "upgrade";
#   proxy_http_version 1.1;
#   proxy_read_timeout 300s;    # <-- CRITICAL: default 60s kills calls
#   proxy_send_timeout 300s;
#   proxy_buffering off;        # <-- stream audio without buffering
#
# ---------------------------------------------------------------------------
# Raw nginx snippet (if bunkerweb lets you add a custom location block)
# ---------------------------------------------------------------------------
# location /api/twilio/media {
#     proxy_pass http://voice-gateway.servarr.svc.cluster.local:8080;
#     proxy_http_version 1.1;
#     proxy_set_header Upgrade $http_upgrade;
#     proxy_set_header Connection "upgrade";
#     proxy_set_header Host $host;
#     proxy_set_header X-Real-IP $remote_addr;
#     proxy_read_timeout 300s;
#     proxy_send_timeout 300s;
#     proxy_buffering off;
# }
#
# location /api/twiml {
#     proxy_pass http://voice-gateway.servarr.svc.cluster.local:8080;
#     proxy_set_header Host $host;
#     proxy_set_header X-Real-IP $remote_addr;
# }
#
# ---------------------------------------------------------------------------
# Optional: Twilio egress IP allowlist
# ---------------------------------------------------------------------------
# Twilio publishes its egress IP ranges. If you want to lock the vhost down
# so only Twilio can reach it, fetch the current ranges from:
#   https://www.twilio.com/docs/api/ip-egress
# and add a bunkerweb allow rule (or nginx 'allow'/'deny' directives):
#
#   allow <twilio-range>;  # repeat per range
#   deny all;
#
# NOTE: Twilio egress IPs change occasionally — prefer the rate-limit approach
# unless you want to maintain an allowlist.
