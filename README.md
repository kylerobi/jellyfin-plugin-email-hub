# Email Hub

A Jellyfin plugin that is one place for your server's email: the SMTP settings, the look of the messages, and where people's addresses come from. Other plugins and scripts can send through it.

Its first feature emails people when something they requested in [Seerr](https://github.com/seerr-team/seerr) (or Jellyseerr) becomes available, with the title, its poster and a button that opens Jellyfin.

Targets **Jellyfin 12** (.NET 10).

## Request emails

- Every few minutes the plugin reads the request list from Seerr with its API key. Nothing is written to Seerr.
- The first check only notes what is already available, so nobody is emailed about old requests. After that, each request is emailed once, when it becomes available.
- Movies: when the movie is available. Shows: when every requested season is available (or as each one is ready, if you turn that on). A season is ready once all its episodes are there; nobody is emailed about single episodes unless you turn on emails for shows still airing. Those cover requested seasons that still have episodes to air, and only episodes from the last two weeks, so a back catalogue being filled in stays quiet.
- Titles that become ready close together go in one email per person. The plugin waits 30 minutes after the first one by default; you can change that, or set it to 0 to send at the next check.
- The button opens a recently added list (`/EmailHub/New`): the newest movies and shows from every library the person can see, read with their own Jellyfin sign-in. It can open the title instead. Each title in the email also links to its own page.
- Nobody is asked for an email address. For each request the plugin uses the first it finds: the address saved by the [Password Reset](https://github.com/kylerobi/jellyfin-plugin-password-reset) plugin, the one given to [Account Requests](https://github.com/kylerobi/jellyfin-plugin-account-requests) at sign-up, then the one on the person's Seerr account. Both plugins are optional, and are only read.
- Emails use the same look as Account Requests' emails when that plugin is installed, or your own logo, banner and colours. The look can be copied from Account Requests or Password Reset.

## Logs

The **Logs** tab lists what the plugin did: every email it sent (including those from other plugins and tests), emails that failed and why, titles waiting to be combined, people it couldn't email, and what the first check noted without emailing anyone. Email addresses aren't logged. The newest 1,000 lines are kept in `log.json` in the plugin's data folder, readable only by the account Jellyfin runs as.

## Sending from other plugins and scripts

`POST /EmailHub/Send` with JSON `{"To": "person@example.com", "Subject": "...", "Html": "<p>...</p>"}` and the header `X-EmailHub-Key`. Give `UserId` (a Jellyfin user id) instead of `To` to use the address on file for that person: from Password Reset, Account Requests or their Seerr account, in that order. The message goes out in the configured look. By default the address answers only on the server itself (localhost; in Docker, inside Jellyfin's own container). **Who can use the send address** on the Other plugins tab can open it to private addresses on the home network, or to anyone with the key. The address itself can be changed there too: the part after the port replaces `/EmailHub/Send`, which then stops answering, and **Restore default** puts it back. Other callers get "not found", and requests through a reverse proxy or tunnel count as coming from outside. The key is made on first start and kept in the plugin's settings file (`plugins/configurations/Jellyfin.Plugin.EmailHub.xml`), where other plugins on the server can read it; the Other plugins tab can make a new one.

### Seerr's own "Request Available" email

Seerr can send a similar email itself (Settings, Notifications, Email). If you use this plugin, turn that one off so people don't get two. This plugin adds an email that follows what is really on your Jellyfin server, a link that opens the title in Jellyfin, the same look as your other plugin emails, and a switch to leave out particular people.

## Install

1. Dashboard, Plugins, Repositories, add `https://raw.githubusercontent.com/kylerobi/jellyfin-plugin-repo/main/manifest.json` (name it `KyleRobi`).
2. Install **Email Hub** from the Catalog and restart Jellyfin.

## Set up

Open **Email Hub** in the Dashboard menu.

1. **Email:** enter your SMTP server (port 587 with TLS; 465 isn't supported), or copy it from Account Requests or Password Reset, then send a sample.
2. **Seerr:** enter its address and API key, then press Save and test. Below that, choose what people get emails about, and enter the address they open Jellyfin on, so the button opens it.
3. **Activity:** press Check now. The first check only notes what's already available.

The **People** tab lists each user and where their address comes from, and lets you leave people out. **Other plugins** has the address for sending through Email Hub and makes a new key.

## Build

```sh
dotnet publish Jellyfin.Plugin.EmailHub/Jellyfin.Plugin.EmailHub.csproj -c Release -o dist
```

The DLL is `dist/Jellyfin.Plugin.EmailHub.dll`.

## License

See [LICENSE](LICENSE).
