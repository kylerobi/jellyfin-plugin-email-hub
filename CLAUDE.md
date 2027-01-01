# Working on this repository

Jellyfin plugin (C#, `Jellyfin.Plugin.EmailHub/`) that is the server's shared email service (SMTP, look, address lookup, `POST /EmailHub/Send` for other plugins) and emails people when media they requested in Seerr becomes available or is declined, or when an issue they reported there is answered, resolved or reopened. Targets **Jellyfin 12 / .NET 10 only**. See README.md for setup and behaviour.

## Test builds before pull requests

The maintainer tests every plugin change on their own Jellyfin server **before** a pull request is opened. Test builds go through the beta catalog, not zip files:

1. Commit the change on the working branch and push it. **Don't open a PR yet.**
2. Push the same commit to the `beta` branch (main + the change). The `beta` job publishes it to `manifest-beta.json`, and the maintainer installs it from the KyleRobi Beta catalog. Tell them the version number and what changed and what to test. Don't send zip files.
3. Open the PR only after the maintainer confirms the build works. If they report a problem, fix it on the same branch and repeat.

Changes that can't affect the DLL (docs only, for example) don't need a test build. Say so and open the PR directly.

### Version numbers

Test builds are numbered `<latest release>.<100 + commit count>`, e.g. `1.0.3.123` (`0.1.0.<n>` before the first release). CI uses the same rule, so a commit gets the same number wherever it's built.
- It's newer than the installed release, so Jellyfin loads the test build.
- It's older than the next release, which replaces it automatically.

### Building the test zip

The plugin targets .NET 10. Install the SDK with `apt-get install -y dotnet-sdk-10.0` if `dotnet --list-sdks` doesn't show 10.x.

```sh
latest=$(git describe --tags --abbrev=0 --match 'v[0-9]*' 2>/dev/null || echo v0.1.0); latest=${latest#v}
IFS=. read -r a b c _ <<< "$latest"
V="$a.$b.$c.$((100 + $(git rev-list --count HEAD)))"
dotnet publish Jellyfin.Plugin.EmailHub/Jellyfin.Plugin.EmailHub.csproj -c Release -o <scratch>/dist \
  -p:AssemblyVersion=$V -p:FileVersion=$V
(cd <scratch>/dist && zip -X <scratch>/email-hub_$V-test.zip Jellyfin.Plugin.EmailHub.dll)
```

Build into a scratch folder, not the repository, and send the zip from a folder the maintainer can open.

To install a test build by hand:
1. Stop Jellyfin.
2. Unzip it so `Jellyfin.Plugin.EmailHub.dll` sits in `plugins/Email Hub_<version>/`.
3. Start Jellyfin and check that Dashboard → Plugins shows that version.

## Testing

- Everything can be tested in Docker: `jellyfin/jellyfin:latest` (12.x) with the DLL in `/config/plugins/EmailHub_<v>/`, `axllent/mailpit` as the SMTP server (port 1025, no TLS), and a small fake Seerr (a script answering `/api/v1/auth/me`, `/settings/about`, `/request`, `/movie/<id>`, `/tv/<id>` with the `X-Api-Key` header). `seerr/seerr` itself also runs (config folder owned by uid 1000); where TMDB is blocked, put a small proxy in front that answers only `/movie/<id>` and `/tv/<id>`, and add rows to its `media` table. Change what the fake returns between checks to move requests from processing to available.
- Finish the startup wizard with `POST /Startup/Configuration`, `/Startup/User`, `/Startup/Complete`. Jellyfin 12 API calls need `Authorization: MediaBrowser Client=..., Token="..."` (X-Emby-Token returns 401). Save settings with `POST /Plugins/<guid>/Configuration`, then use `POST /EmailHub/Check` instead of waiting for the timer.
- The admin page lives inside the Jellyfin dashboard: `/web/#/configurationpage?name=Email%20Hub` (Playwright after signing in at `/web/#/login`).

## How it works

- `Notifier` (a hosted service) lists Seerr's requests every few minutes. The first check only records what is already available (`state.json` baseline) so nobody is emailed about old requests. After that each request is emailed once: movies when `media.status` is 5; shows when every requested season is available (or each one, if `NotifyPartialShows`). Seerr marks a season available only when all its episodes are there. Ready requests are held as `queued` for `CombineMinutes` from the first one, then sent as one email per person; a custom message without `{items}` is sent per title.
- Every Seerr email has its own switch: `Enabled` (ready; sub-switches `NotifyMovies`/`NotifyShows`), `NotifyDeclined`, `NotifyIssueReplies`, `NotifyIssueResolved`, `NotifyIssueReopened`. New ones are off by default. Turning one on, another Seerr address or Start over notes what's there without emailing (`Notifier.OnSettingsSavedAsync` does that right away for issues and declines), and turning one off forgets it.
- `IssueNotifier` (called by `Notifier`): Seerr's issue list has each issue's status, who changed it (`modifiedBy`) and comment numbers, but not the comments' authors. `state.json` keeps the newest comment number, which issues are resolved and what still has to be sent; only those issues are read one by one. Never log what people wrote.
- `DeclineNotifier` (called by `Notifier`): an API call acts as Seerr's admin, so Seerr can't tell who declined. Requests listed under `Declined` in `SeerrRequestRules/state.json` are skipped; keep that in step with that plugin. It writes the file just after declining, so a fresh decline waits for the next check, and nothing is sent while the file can't be read.
- `Web/new.html` is the recently added page (`GET /EmailHub/New`, anonymous): it only holds markup, and reads `/Items/Latest` with the token the web client keeps in `localStorage.jellyfin_credentials`.
- Addresses come from `EmailLookup`, which only reads other plugins' files: `PasswordReset/users.json`, `AccountRequests/requests.json` (Approved), then the Seerr requester's email. Without a request (`/EmailHub/Send` with a `UserId`, the People tab) the last step is `SeerrAddresses`, the Seerr user list held in memory for 5 minutes; use `FindAsync` there so it's fresh. Keep those file formats in step with the two plugins.
- `Mailer` and `EmailLook` started as copies of Password Reset's, so the emails share the look of Account Requests' emails. Email Hub also has its own logo and banner uploads.
- `LogStore` (`log.json`) feeds the Logs tab. Never put an address in it, and never let a log failure stop an email. An `Entry` that is `Noted` (waiting, no title) was only seen by the first check and nothing was sent.
- `HubApi` is what other plugins on the server call, by reflection, to send only their content through this plugin's mail server and look. Its names and signatures are a contract with Account Requests and Password Reset.
- `NotifyEpisodes`: episodes come from Jellyfin's library (Seerr only knows whole seasons), and only for the season in Seerr's `nextEpisodeToAir`.
- `configPage.html` uses the same layout, styles and info popups as Password Reset's and Account Requests' settings pages (tabs, cards, `eh-more` text turned into ⓘ popups, live preview, Save bar). Keep them alike.
- `POST /EmailHub/Send` is anonymous but needs `X-EmailHub-Key` = `SendKey` in this plugin's config XML. It's for scripts; plugins use `HubApi`. `SendAccess` (setting `SendFrom`, `plugins` by default, which refuses every HTTP caller; installs from 1.0.0 or earlier keep their saved `server`) decides who can reach it before the key is checked; anything with a proxy header counts as outside. `SendAddress` can give it another path: `SendAddressHook` (an `IStartupFilter`) passes POSTs with a key header at that path on to the action, and the default path then returns 404.
- State and settings hold addresses and keys, so they are written with `PrivateFile` (owner-only).

## Releases

- Versions below 1.0.0 (v0.x) are beta releases, listed in the KyleRobi Beta catalog. v1.0.0 is the first production release.
- Beta builds: push to the `beta` branch (main + the change). The `beta` job publishes a pre-release tagged `beta-<version>` and adds it to `manifest-beta.json` on main, which the KyleRobi Beta catalog reads. Pushing `beta` is the normal way to hand the maintainer a test build.

- Releases happen after the PR is merged, from the latest `main`. Claude publishes them with the **Publish release** button, but only after asking the maintainer and getting a yes each time:
  `gh api -X POST repos/kylerobi/jellyfin-plugin-email-hub/actions/workflows/build.yml/dispatches -f ref=main -f 'inputs[release_version]=X.Y.Z' -f 'inputs[changelog]=What changed, for people updating'`
  (or Actions → Build → Run workflow on `main`). The workflow creates the `vX.Y.Z` tag and release, then updates `manifest.json`. The maintainer can still release by creating a `vX.Y.Z` tag on GitHub.
- Don't delete or recreate a release after the workflow has run: the zip is attached to the original release, so a recreated one has no download and Jellyfin fails to install it.
- The release job refuses tags that aren't the latest commit on `main`, checks the uploaded zip, then commits the new version to `manifest.json` on `main`. Never edit `manifest.json` by hand except to remove a broken entry or reword a version's `changelog`.
- A release's version can't be reused. If a release goes wrong, release the next version.

## Changelogs

Jellyfin shows each version's `changelog` in its plugin catalog, so people can see why they should update. Write it for them: what changed or got fixed, in plain words, not how the code changed.
- **Release:** pass `inputs[changelog]` to the Publish release button. Left blank, `scripts/changelog.py` lists the commits since the last release that changed the plugin's source (docs, workflow and manifest commits are left out).
- **Beta:** the commits on `beta` that aren't on `main` yet are listed the same way.
- A commit whose subject doesn't suit users can carry its own text as one or more `Changelog: ...` lines in its message; `Changelog: none` leaves it out.

## Tabs and Menus notice

The settings page starts with a notice that asks for the Tabs and Menus plugin (`needsTabsAndMenus`). Every plugin of the catalog has the same block; its source is `docs/needs-tabs-and-menus.html` in jellyfin-plugin-tabs-and-menus. Change it there first, then copy it.
