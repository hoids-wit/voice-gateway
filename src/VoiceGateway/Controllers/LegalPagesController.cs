using Microsoft.AspNetCore.Mvc;

namespace VoiceGateway.Controllers;

/// <summary>
/// Public legal pages required for A2P 10DLC campaign registration
/// (Twilio reviewers click these links). Served as plain HTML at
/// /privacy and /terms on the gateway's public hostname.
///
/// Keep the content in sync with what was submitted to the Twilio
/// campaign registration. Brand name: Petecca Home (sole proprietor
/// registration under Nik Petecca).
/// </summary>
[ApiController]
[Route("")]
public class LegalPagesController : ControllerBase
{
    /// <summary>GET /privacy - the campaign privacy policy.</summary>
    [HttpGet("privacy")]
    [Produces("text/html")]
    public IActionResult Privacy() =>
        Content(PrivacyHtml, "text/html", System.Text.Encoding.UTF8);

    /// <summary>GET /terms - the campaign terms &amp; conditions.</summary>
    [HttpGet("terms")]
    [Produces("text/html")]
    public IActionResult Terms() =>
        Content(TermsHtml, "text/html", System.Text.Encoding.UTF8);

    private const string PrivacyHtml = """
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>Privacy Policy - Petecca Home Voice Gateway</title>
  <style>
    body { font-family: system-ui, sans-serif; max-width: 46rem; margin: 2rem auto;
           padding: 0 1rem; line-height: 1.55; color: #1a1a1a; }
    h1 { font-size: 1.5rem; }
    h2 { font-size: 1.1rem; margin-top: 1.5rem; }
    footer { margin-top: 2rem; color: #666; font-size: 0.85rem; }
  </style>
</head>
<body>
  <h1>Privacy Policy</h1>
  <p><strong>Petecca Home Voice Gateway</strong> (a sole proprietorship of Nik
  Petecca, &ldquo;we&rdquo;, &ldquo;us&rdquo;). Last updated: December 20, 2026.</p>

  <nav aria-label="Related legal information">
    <a href="/terms">Terms &amp; Conditions</a>
  </nav>

  <h2>What data we process</h2>
  <ul>
    <li><strong>SMS:</strong> your phone number, message content and delivery
    information (such as the message identifier and delivery status available
    from our messaging provider). We obtain agreement to receive notifications
    before sending them. The operator is responsible for documenting consent
    separately; the gateway itself does not have a consent-date registry.</li>
    <li><strong>Voice calls:</strong> your phone number, call identifiers and
    status, live audio from the call, the text recognized from your speech,
    and the AI assistant's responses. Conversation context and instructions
    relevant to the call may also be processed.</li>
    <li><strong>Operations:</strong> technical and diagnostic information may
    be retained in application or network logs for troubleshooting and
    security.</li>
  </ul>

  <h2>How we use this information</h2>
  <p>We use this information to make and manage non-marketing calls, send
  appointment confirmations, scheduling updates and related alerts to
  people who have agreed to receive them, and operate and troubleshoot the
  gateway. We do not use your number for marketing or promotional messages.</p>
  <p>SMS frequency varies with scheduling activity and relevant events;
  we do not send recurring or bulk campaigns. Message and data rates may
  apply.</p>

  <h2>Service providers and sharing</h2>
  <ul>
    <li><strong>Twilio:</strong> processes phone numbers, call audio and
    metadata, and SMS content and delivery information to provide telephony
    and messaging services, including opt-out handling.</li>
    <li><strong>Microsoft Azure AI Speech:</strong> receives live speech audio
    for speech recognition and receives assistant response text for speech
    synthesis.</li>
    <li><strong>Microsoft Azure OpenAI:</strong> processes recognized speech
    as text, conversation context and instructions to generate AI assistant
    responses.</li>
  </ul>
  <p>We do not sell personal information or share mobile numbers or personal
  information with third parties or affiliates for marketing or promotional
  purposes. SMS opt-in data and consent are not shared with third parties
  or affiliates, except messaging service providers acting on our behalf
  as necessary to deliver messages and honor opt-out requests. Those
  providers are not authorized by us to use SMS opt-in data or consent for
  their own marketing or promotional purposes.</p>

  <h2>Audio, transcripts and retention</h2>
  <p>Voice audio is streamed for real-time processing. The gateway does not
  implement persistent audio recording. It does retain text transcripts in
  memory, including recognized speech and assistant replies, with up to
  200 conversation turns per call. It retains the latest 20 completed calls
  with their destination numbers and transcripts in a bounded in-memory
  archive. Older completed calls are evicted as the archive fills. These
  in-memory transcripts do not survive a gateway process restart.</p>
  <p>These limits describe the gateway's own transcript storage, not a fixed
  time limit or a guarantee of deletion from other copies. Service providers
  may retain call or messaging records or processing data according to their
  service settings, policies and applicable obligations. Logs, consent or
  opt-out records, and any copies retrieved by the operator may have different
  retention periods.</p>

  <h2>Opting out and data requests</h2>
  <p>You can opt out of SMS notifications at any time by replying STOP to
  the sending number or contacting us directly. The provider may retain
  your number on a suppression list to enforce your opt-out. Opting out
  stops further notification messages unless you opt in again; it does
  not automatically delete existing records, and an opt-out confirmation
  may still be sent.</p>
  <p>You may ask us to stop voice calls or request access to or deletion of
  your information by using the contact details below. We will respond and
  address such requests subject to applicable obligations and the practical
  limits of our systems and service providers.</p>

  <h2>Contact</h2>
  <p>For questions, privacy requests or help, contact Nik Petecca, the
  operator of Petecca Home Voice Gateway, at
  <a href="mailto:niklis.petecca@gmail.com">niklis.petecca@gmail.com</a>.
  For SMS help, you may also reply HELP to the sending number.</p>

  <footer>Petecca Home Voice Gateway &mdash; see our
  <a href="/terms">Terms &amp; Conditions</a>.</footer>
</body>
</html>
""";

    private const string TermsHtml = """
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>Terms &amp; Conditions - Petecca Home Voice Gateway</title>
  <style>
    body { font-family: system-ui, sans-serif; max-width: 46rem; margin: 2rem auto;
           padding: 0 1rem; line-height: 1.55; color: #1a1a1a; }
    h1 { font-size: 1.5rem; }
    h2 { font-size: 1.1rem; margin-top: 1.5rem; }
    footer { margin-top: 2rem; color: #666; font-size: 0.85rem; }
  </style>
</head>
<body>
  <h1>Terms &amp; Conditions</h1>
  <p><strong>Petecca Home Voice Gateway</strong> (a sole proprietorship of Nik
  Petecca). Last updated: December 20, 2026.</p>

  <nav aria-label="Related legal information">
    <a href="/privacy">Privacy Policy</a>
  </nav>

  <h2>SMS Terms</h2>
  <p>By separately agreeing to receive text messages from Petecca Home Voice
  Gateway, you agree to the following SMS terms. Agreement to these terms
  alone does not constitute consent to receive messages.</p>
  <ul>
    <li><strong>Messages you will receive:</strong> appointment confirmations,
    scheduling updates, and related alerts from our personal voice/SMS
    gateway. No marketing or promotional messages.</li>
    <li><strong>Message and data rates may apply.</strong> Standard carrier
    message and data rates apply depending on your mobile plan.</li>
    <li><strong>Frequency:</strong> message frequency varies with relevant
    events (for example, an appointment is confirmed or changed).
    We do not send recurring or bulk campaigns.</li>
    <li><strong>Opt-out:</strong> you may cancel SMS notifications at any
    time by replying STOP to the sending number or by contacting us directly.
    We will stop sending notification messages unless you opt in again.
    You may receive an opt-out confirmation; the provider may retain your
    number on its suppression list to enforce the request.</li>
    <li><strong>Help:</strong> reply HELP to the sending number, or email
    <a href="mailto:niklis.petecca@gmail.com">niklis.petecca@gmail.com</a>
    for assistance.</li>
    <li><strong>Carriers:</strong> carrier networks are not responsible for
    delayed or undelivered messages.</li>
  </ul>
  <p>See our <a href="/privacy">Privacy Policy</a> for information on how
  numbers, messages and consent information are handled.</p>

  <h2>Voice calls</h2>
  <p>The gateway is intended for non-marketing scheduling, coordination and
  related notifications. Calls may be placed using an automated AI voice
  assistant rather than a human operator. Your speech is processed in real
  time to generate spoken AI responses, and text transcripts may be retained
  as described in our <a href="/privacy">Privacy Policy</a>.</p>
  <p>AI responses can be inaccurate; please confirm important appointment
  or scheduling details with the operator as needed. You may ask us directly
  to stop future voice calls. SMS consent alone is not consent to automated
  voice calls, and ending SMS notifications does not automatically stop voice
  calls.</p>

  <h2>Contact</h2>
  <p>Questions about these terms or help with the service: contact Nik
  Petecca, the operator of Petecca Home Voice Gateway, at
  <a href="mailto:niklis.petecca@gmail.com">niklis.petecca@gmail.com</a>.</p>

  <footer>Petecca Home Voice Gateway &mdash; see our
  <a href="/privacy">Privacy Policy</a>.</footer>
</body>
</html>
""";
}