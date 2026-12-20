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

  <h2>What data we collect</h2>
  <p>When you provide your phone number to us (verbally, by phone or in
  person) and agree to receive messages from our voice gateway, we collect:
  your phone number, the date you agreed, and the messages we send you in
  connection with that agreement (such as appointment confirmations and
  scheduling updates).</p>

  <h2>How it is used</h2>
  <p>Your phone number is used solely to send you the notifications you
  agreed to receive: appointment confirmations, scheduling updates, and
  related alerts from our personal voice/SMS gateway. We do not use your
  number for marketing or promotional messages of any kind.</p>

  <h2>Sharing</h2>
  <p>We do not sell or share your SMS opt-in data or personal information
  with third parties for marketing purposes. Message content is processed
  by our telephony provider (Twilio) solely to deliver messages to you.</p>

  <h2>Opting out</h2>
  <p>You can opt out at any time by replying STOP to any message from this
  number, or by asking us directly to remove your number. We will remove
  your number from our system promptly.</p>

  <h2>Contact</h2>
  <p>Questions about this policy or your data: contact Nik Petecca, the
  operator of Petecca Home Voice Gateway.</p>

  <footer>Petecca Home Voice Gateway &mdash; privacy policy for the
  associated SMS campaign.</footer>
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

  <h2>SMS Terms</h2>
  <p>By agreeing to receive text messages from Petecca Home Voice Gateway,
  you agree to the following SMS terms:</p>
  <ul>
    <li><strong>Messages you will receive:</strong> appointment confirmations,
    scheduling updates, and related alerts from our personal voice/SMS
    gateway. No marketing or promotional messages.</li>
    <li><strong>Message and data rates may apply.</strong> Standard carrier
    message and data rates apply depending on your mobile plan.</li>
    <li><strong>Frequency:</strong> messages are sent only when something
    relevant occurs (for example, an appointment is confirmed or changed).
    We do not send recurring or bulk messages.</li>
    <li><strong>Opt-out:</strong> you may cancel the message subscription at
    any time by replying STOP to any message, or by asking us to remove
    your number. After opt-out we will not send you further messages.</li>
    <li><strong>Help:</strong> for help, reply HELP to any message or contact
    the operator directly.</li>
    <li><strong>Carriers:</strong> carrier networks are not responsible for
    delayed or undelivered messages.</li>
  </ul>

  <h2>Voice calls</h2>
  <p>Our gateway may also place voice calls related to the same
  appointments and notifications. Call content is limited to scheduling
  and coordination; no marketing calls are made.</p>

  <h2>Contact</h2>
  <p>Questions about these terms: contact Nik Petecca, the operator of
  Petecca Home Voice Gateway.</p>

  <footer>Petecca Home Voice Gateway &mdash; terms &amp; conditions for the
  associated SMS campaign.</footer>
</body>
</html>
""";
}