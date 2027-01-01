# Email Hub

A Jellyfin plugin that is one place for your server's email: the mail server, the look of the messages, and where people's addresses come from.

- **Request emails:** people get an email when something they requested in [Seerr](https://github.com/seerr-team/seerr) (or Jellyseerr) is ready to watch.
- **Declined requests:** people get an email when an administrator declines their request, with a note you write. Off until you turn it on.
- **Issues:** when someone reports a problem with a title in Seerr, they get an email when it's answered, marked as resolved or opened again. Each has its own switch, off until you turn it on.
- **Shared by other plugins:** [Password Reset](https://github.com/kylerobi/jellyfin-plugin-password-reset) and [Account Requests](https://github.com/kylerobi/jellyfin-plugin-account-requests) can send through it, so the mail server and look are set up once.
- **Other apps and scripts, if you allow it:** send an email with one web request and a key, for example when a backup finishes. By default only Jellyfin plugins can send. As options, you can also allow programs on the same server (localhost), or further, devices on your home network (LAN).
- **One look:** your logo or banner and colours on every email, with a live preview.
- **Finds addresses by itself:** Jellyfin has no email field, so it uses the address held by Password Reset, Account Requests or Seerr.
- **Logs:** what was sent, what is waiting and what failed, without anyone's address in it.

Requires **Jellyfin 12** and an SMTP mail server. No other plugins are needed. Seerr is only needed for the emails about requests and issues.

[Screenshots](#screenshots) · [Install](#install) · [Set up](#set-up) · [Request emails](#request-emails) · [Declined requests](#declined-requests) · [Issues](#issues) · [Sending your own emails](#sending-your-own-emails) · [Compatibility](#compatibility) · [Security and privacy](#security-and-privacy) · [Troubleshooting](#troubleshooting)

## Screenshots

Screenshots are from a stock Jellyfin 12.4 web client with no custom CSS, using sample data.

<p align="center">
  <img src="docs/screenshots/request-email.png" width="440" alt="A request email: Your requests are ready, with a card and poster for each of three titles and a button to see what is new">
</p>

<p align="center">
  <img src="docs/screenshots/issue-reply-email.png" width="440" alt="An issue reply email: a card with the show, its season and episode and what the person reported, then the reply and a button to view the issue">
</p>

<p align="center">
  <img src="docs/screenshots/issue-resolved-email.png" width="440" alt="An issue resolved email: a card with the show and what the person reported, and a button to view the issue">
</p>

<p align="center">
  <img src="docs/screenshots/declined-email.png" width="440" alt="A declined request email: a card with the movie, a note from the administrator and a button to the person's requests">
</p>

<p align="center">
  <img src="docs/screenshots/admin-seerr.png" width="800" alt="The Seerr tab: Seerr address and API key, a switch for each email about requests and issues with its options, wording and preview below it, and timing">
</p>

<p align="center">
  <img src="docs/screenshots/admin-seerr-wording.png" width="800" alt="The declined email opened on the Seerr tab: its subject, what to tell people, a live preview and a button to send a sample">
</p>

<p align="center">
  <img src="docs/screenshots/admin-email.png" width="800" alt="The Email tab: mail server and look, with a live preview">
</p>

<p align="center">
  <img src="docs/screenshots/admin-people.png" width="800" alt="The People tab: the order addresses are looked up in, and where each user's address comes from">
</p>

<p align="center">
  <img src="docs/screenshots/admin-logs.png" width="800" alt="The Logs tab: emails that were sent, one that failed with the reason, and a person without an address">
</p>

## Install

1. In Jellyfin, open **Dashboard → Plugins → Repositories** and add:
   - Name: `KyleRobi`
   - URL: `https://raw.githubusercontent.com/kylerobi/jellyfin-plugin-repo/main/manifest.json`
2. Install **Email Hub** from the catalog and restart Jellyfin.

**Tabs and Menus:** Email Hub is meant to run together with [Tabs and Menus](https://github.com/kylerobi/jellyfin-plugin-tabs-and-menus). If that plugin is missing, the settings page offers to install it; if you still have Custom Tabs, it offers to replace it and keeps your tabs and settings. Email Hub works without it too.

## Set up

Open **Email Hub** in the Dashboard menu.

1. **Email:** enter your mail server, or copy it from Account Requests or Password Reset, then send a sample. Port 587 with TLS works with most providers; port 465 isn't supported. Use an app password if your provider needs one.
2. **Seerr:** enter its address as Jellyfin reaches it (for example `http://seerr:5055` on the same Docker network) and its API key (Seerr → Settings → General), then press **Save and test**. Below that, choose what people get emails about, and enter the address they open Jellyfin on, so the button in the email opens it.
3. **Activity:** press **Check now**. The first check only notes what's already available.
4. **Password Reset and Account Requests** (optional): in each plugin's settings, set **Send emails with** to **Email Hub**.

Seerr can send its own "Request Available", "Request Declined", "Issue Comment", "Issue Resolved" and "Issue Reopened" emails (Settings → Notifications → Email). Turn off the ones Email Hub sends, or people get two.

### The tabs

| Tab | What it's for |
| --- | --- |
| Activity | When Seerr was last checked, recent request emails, and **Check now**. |
| Seerr | The connection to Seerr, a switch for each email about requests and issues with its options, wording and preview, and timing. |
| People | Where each person's address comes from, and who shouldn't get emails about requests and issues. |
| Email | The mail server and the look of every email, with a preview. |
| Other plugins | Who can send through Email Hub and, for scripts, the address to use and a button to make a new key. |
| Logs | Everything the plugin did, with filters and search. |

## Emails about Seerr

Every email has its own switch on the Seerr tab, and each works without the others:

| Email | Goes to | By default |
| --- | --- | --- |
| A request is ready to watch (movies and shows separately) | Who requested it | On |
| A request is declined | Who requested it | Off |
| Someone replies to an issue | Who reported it | Off |
| An issue is marked as resolved | Who reported it | Off |
| An issue is opened again | Who reported it | Off |

Only what happens after you turn one on is emailed. What happens while it's off isn't sent later. Updating keeps the choices you made.

## Request emails

- Every few minutes the plugin reads the request list from Seerr. Nothing is changed in Seerr.
- The first check only notes what is already available, so nobody is emailed about old requests. After that, each request is emailed once, when it becomes available.
- **Movies:** when the movie is available.
- **Shows:** when every requested season is available, or as each one is ready if you turn that on. A season is ready once all its episodes are there.
- **Single episodes:** never, unless you turn on emails for shows still airing. Those only cover requested seasons with episodes still to air, and only episodes from the last two weeks, so a back catalogue being filled in stays quiet.
- **Combined:** titles that become ready close together go in one email per person. The plugin waits 30 minutes after the first one by default. Set it to 0 to send at the next check.
- **The button** opens a recently added list (`/EmailHub/New`) with the newest movies and shows from every library the person can see, or the title itself. Each title in the email also links to its own page.
- **Wording:** the subject and message can be edited under **Wording and preview**, below the switch on the Seerr tab. The ⓘ next to the message lists the placeholders.

## Declined requests

Turn on **When a request is declined** on the Seerr tab.

- The person gets an email at the next check, every 5 minutes by default. Several declined requests found in one check share an email.
- Seerr doesn't keep a reason for declining. The email says what you write under **What to tell them**, in **Wording and preview** below the switch, which is the same for every declined request. You can leave it blank.
- Requests declined by the [Seerr Request Rules](https://github.com/kylerobi/jellyfin-plugin-seerr-request-rules) plugin are left out, because it has its own email that says what to watch first. Seasons it takes off a request don't count as declined. With that plugin installed, a request declined less than 30 seconds before a check waits for the next one.
- **The button** opens the person's requests in Seerr. It needs the **Application URL** in Seerr's own settings (Settings → General), and is left out if that's blank.

## Issues

There are three switches on the Seerr tab: **When someone replies**, **When it's marked as resolved** and **When it's opened again**.

- The person who reported the issue gets the email at the next check, every 5 minutes by default.
- The email shows the title, the season and episode, what they reported, and the reply with who wrote it.
- Replies to the same issue found in one check share an email, together with the news that it's resolved or opened again.
- Nobody is emailed about what they did themselves.
- An issue that is resolved and opened again between two checks isn't emailed. A reply that is deleted before the check isn't either.
- **The button** opens the issue in Seerr, using the **Application URL** in Seerr's own settings. If that's blank, it opens the title in Jellyfin.
- **Wording:** the three emails share a subject and message, which can be edited under **Wording and preview** below the switches.

An email about a declined request or an issue that can't be sent is tried three times.

## Where addresses come from

For each person the plugin uses the first address it finds:

1. The one saved in the [Password Reset](https://github.com/kylerobi/jellyfin-plugin-password-reset) plugin.
2. The one given to [Account Requests](https://github.com/kylerobi/jellyfin-plugin-account-requests) at sign-up.
3. The one on their Seerr account.

Both plugins are optional and only read, and each can be switched off as a source. Nobody is asked for an address. Someone without one gets no email, and is listed as "No address found" on the People tab.

## Sending your own emails

### From a script or another app

This is off by default. First choose who can send under **Who can send through Email Hub** on the Other plugins tab (see [below](#who-can-send)).

Send a `POST` request to `/EmailHub/Send` with the key in the `X-EmailHub-Key` header and a JSON message:

```sh
curl -X POST http://localhost:8096/EmailHub/Send \
  -H "X-EmailHub-Key: YOUR-KEY" \
  -H "Content-Type: application/json" \
  -d '{"To": "person@example.com", "Subject": "Backup finished", "Html": "<p>The nightly backup finished without errors.</p>"}'
```

The key is the `SendKey` value in the plugin's settings file, `plugins/configurations/Jellyfin.Plugin.EmailHub.xml` in Jellyfin's data folder. It's made on first start.

**What you can send**

| Field | Needed | What it is |
| --- | --- | --- |
| `To` | This or `UserId` | One email address. |
| `UserId` | This or `To` | A Jellyfin user's id. The email goes to the address found for that person (see [above](#where-addresses-come-from)). |
| `Subject` | Yes | The subject, as plain text. |
| `Html` | Yes | The message, as HTML. |

- A piece of HTML, such as `<h1>Hello</h1><p>...</p>`, is placed in your layout, with your logo and colours around it.
- A complete page, with its own `<html>` tag, is sent exactly as it is.
- Pictures in the message have to be links to pictures online. Attachments aren't supported.
- Each request sends one email to one person, and can be up to 2 MB.
- The **Who gets these emails** list on the People tab doesn't apply here: it's only for emails about requests and issues.

**What comes back**

| Answer | Meaning |
| --- | --- |
| `200` | The mail server accepted the email. |
| `400` | Something in the message is missing or wrong, there's no address for that user, or the mail server refused it. The answer says which. |
| `401` | The key is missing or wrong. |
| `404` | This caller isn't allowed to send (see below), or the address was changed. |

### Who can send

Other Jellyfin plugins always can. **Who can send through Email Hub** on the Other plugins tab decides who else can, with the key:

| Setting | Who can send, with the key |
| --- | --- |
| Jellyfin plugins only (default) | Nobody outside Jellyfin. Requests to the address are refused, even with the right key. |
| Also this server (localhost) | Programs on the same machine. If Jellyfin runs in Docker, that means inside its own container, for example with `docker exec`. |
| Also devices on the home network | The same, and other containers and devices with a private address (`10.x.x.x`, `172.16.x.x` to `172.31.x.x`, `192.168.x.x`) that connect to Jellyfin directly. Choose this for scripts on the Docker host. |
| Anyone with the key | Everyone who can reach Jellyfin, including from the internet if it's public. |

The part of the address after the port can be changed there too. `/EmailHub/Send` then stops answering. **Restore default** puts both settings back.

Version 1.0.0 allowed the server itself by default. Updating keeps the setting you have, so scripts that work now keep working. Choose **Jellyfin plugins only** if you don't use any.

<p align="center">
  <img src="docs/screenshots/admin-other-plugins.png" width="800" alt="The Other plugins tab: who can send through Email Hub, set to Jellyfin plugins only">
</p>

### From another Jellyfin plugin

Plugins on the same server don't need the address or the key. They hand over the recipient, subject and message through the static class `Jellyfin.Plugin.EmailHub.HubApi`, found with reflection because plugins can't reference each other's files:

| Member | What it does |
| --- | --- |
| `bool IsReady` | Whether Email Hub is running and its mail server is filled in. |
| `string AccentColor` | The colour for buttons and links, such as `#00a4dc`. |
| `Task SendAsync(string to, string subject, string html, string serverName, CancellationToken ct)` | Sends the message in the shared look. Fails with a readable reason if it can't be sent. |
| `Task<string> PreviewAsync(string html, string serverName, CancellationToken ct)` | The finished email as a web page, for a preview. |

[EmailHubBridge.cs](https://github.com/kylerobi/jellyfin-plugin-password-reset/blob/main/Jellyfin.Plugin.PasswordReset/Services/EmailHubBridge.cs) in Password Reset is a complete example. Password Reset and Account Requests go back to their own mail server while Email Hub isn't ready.

## Compatibility

- **Required:** Jellyfin 12 or newer and an SMTP mail server (port 587 with STARTTLS, or your provider's TLS setting).
- **Needed only for emails about requests and issues:** a [Seerr](https://github.com/seerr-team/seerr) or Jellyseerr server. Turn off Seerr's own version of each email you turn on here, or people get two.
- **Optional plugins:** [Password Reset](https://github.com/kylerobi/jellyfin-plugin-password-reset) and [Account Requests](https://github.com/kylerobi/jellyfin-plugin-account-requests) (they can send through Email Hub, and their addresses are used as a source; each needs a version with the "Send emails with: Email Hub" setting), and any other Jellyfin plugin that calls Email Hub to send.
- **Tested with:** Jellyfin 12.4 in Docker, with Password Reset and Account Requests sending through it, and Seerr 3.5.2. Emails about issues, declined requests and movie requests were tested with that Seerr, using stand-in title details, and declined requests also together with Seerr Request Rules 1.0.0. Show requests were tested against a stand-in Seerr. Not tested: Jellyseerr.

## Security and privacy

**Who can do what**

- The settings, logs and every other function are for Jellyfin administrators only. Two addresses answer without a Jellyfin sign-in:
  - `/EmailHub/Send`, which needs the key and an allowed caller. By default no caller is allowed: it answers "not found", even with the right key.
  - `/EmailHub/New`, the recently added page. By itself it only shows your server's name and accent colour. The list is loaded with the visitor's own Jellyfin sign-in, so they only see what they already can.
- Requests that come through a reverse proxy or tunnel count as coming from outside, even if it runs on the same machine. The plugin recognises them by the headers proxies add, such as `X-Forwarded-For`. A proxy that adds none of them looks like a local device, so if yours is set up that way, don't allow this server or the home network.

**The send key**

- Treat it like a password. Whoever has it, and is allowed to connect, can send any message to any address in your server's name. There's no limit on how many.
- If it may have leaked, press **Make a new key**. The old one stops working right away.
- With a plain `http://` address, the key travels unencrypted, so only use that on a network you trust.
- Other plugins don't need the key, because every Jellyfin plugin runs with full access to the server. Only install plugins you trust.

**What is stored, and where**

- The settings file holds the mail password, the Seerr API key and the send key. They aren't encrypted, but on Linux and macOS only the account Jellyfin runs as can open the file. Administrators can see them through Jellyfin.
- `EmailHub/state.json` and `EmailHub/log.json`, in Jellyfin's plugin configurations folder, hold titles, subjects, usernames and results, with the same protection. Email addresses, the messages themselves and the text of issues and replies aren't kept in them. The log keeps the newest 1,000 lines and can be cleared on the Logs tab.
- Jellyfin's own log gets the subject of each email that was sent.

**What leaves your server**

- Emails go to the mail server you enter. With TLS on, the connection has to be encrypted and the server's certificate valid, or nothing is sent.
- Seerr is only read. Its API key is never passed on if Seerr's address redirects to another host or port.
- Posters in emails about requests and issues are links to The Movie Database (`image.tmdb.org`), so the reader's mail app loads them from there. Your logo or banner travels inside the email. If you enter a web address for the logo instead of uploading one, the server fetches it from there.
- Titles, usernames and what people wrote in an issue are escaped before they go into an email. The HTML in messages from scripts and plugins is sent as it's given, so escape anything in it that other people typed.

## Troubleshooting

- **Nobody gets an email:** look at the Logs tab first. It shows failures with the mail server's reason, and people without an address.
- **Nothing happened after the first check:** that's expected. It only notes what's already available. Emails start with the next request that becomes available.
- **A script gets `404`:** the caller isn't allowed. Only Jellyfin plugins can send until you change **Who can send through Email Hub**. In Docker, scripts on the host need **Also devices on the home network** and the direct address, not the one through your proxy.
- **"Port 465 isn't supported":** use port 587 with TLS on.
- **People get two emails:** turn off Seerr's own version of the emails you turned on here.

## Build

```sh
dotnet publish Jellyfin.Plugin.EmailHub/Jellyfin.Plugin.EmailHub.csproj -c Release -o dist
```

The DLL is `dist/Jellyfin.Plugin.EmailHub.dll`.

## License

See [LICENSE](LICENSE).
