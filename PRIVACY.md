# Privacy

Rigvet reads information about your own device and shows it to you. That's all it does with it.

## Network calls

Rigvet sends nothing on its own: no background requests, no automatic update check, no telemetry. The only network traffic comes from the **Network tools** and the **Check for updates** button, and only when you press them.

| Tool | Contacts | What is sent | When |
| --- | --- | --- | --- |
| Speed test | `speed.cloudflare.com` (`/__down`, `/__up`) | HTTPS requests with a generic `rigvet/<version>` user agent; random filler data for the upload test. Cloudflare sees your IP address, as with any website. A test can transfer several hundred MB on a fast line. | Only when you press **Start test** |
| Ping, Traceroute | The host you enter (and, for traceroute, the routers on the way) | ICMP echo requests with 32 bytes of zeros | Only when you press **Start** |
| DNS lookup | Your computer's configured DNS servers | A name or reverse-address query for what you entered | Only when you press **Start** |
| Port check | The host and port you enter | A TCP connection attempt, closed right away; no data | Only when you press **Start** |

The speed test shows your public IP and Cloudflare location from Cloudflare's own response headers; Rigvet doesn't call any IP or geolocation service. Results are not saved or sent anywhere.

The **Adapters** page and everything outside Network tools read local information only. The links on the Home page open in your browser; Rigvet itself doesn't fetch them.

**Check for updates** (Home page) contacts GitHub only when you press its buttons:

| Feature | Contacts | What is sent | When |
| --- | --- | --- | --- |
| Check for updates | `api.github.com` (`/repos/rigvet/rigvet/releases/latest`) | One HTTPS GET with a generic `rigvet/<version>` user agent. No cookies, IDs, hardware or system data. GitHub sees your IP address, as with any website. | Only when you press **Check for updates**; never at startup or on a timer |
| In-app update (installed copies only) | `github.com` and GitHub's release-file servers it redirects to (`objects.githubusercontent.com`, `release-assets.githubusercontent.com`) | HTTPS GETs of that release's `SHA256SUMS` and setup `.exe`, same user agent, nothing else | Only after **Update…** and then **Update now** |

The setup is saved to `%TEMP%\rigvet-update-<random>\`. Rigvet checks its size and SHA-256 against the release's `SHA256SUMS` before running it and deletes it if the check fails or you cancel. Portable copies never download anything; they show the latest version and link to the website.

## Storage tools and local files

The storage tools (Benchmark, Format, Flash image, Clean up) work only on this computer and make no network calls.

- **Benchmark** writes one temporary test file (`rigvet-bench\rigvet-bench-*.tmp` on the volume you test) and deletes it when the test ends.
- **Format, Flash image and system-folder cleanup** run in an administrator helper (`rigvet.exe --helper`) that Rigvet starts through the Windows UAC prompt. It talks only to the Rigvet window that started it, over a local named pipe that only your user account can open.
- Every format, flash and cleanup run adds one line per step to a local **audit log**, `%LOCALAPPDATA%\rigvet\audit.log`: time, action, disk model/serial/size or cleanup category, result, and counts or bytes. It never leaves your computer; delete it whenever you like.
- **Clean up** deletes only what you reviewed in the scan. It never touches cookies, browsing history, saved passwords or the registry.

## Diagnostics pages

These pages read only from this computer and make no network calls.

- **Battery history** runs Windows' own `powercfg /batteryreport` into a temporary file, reads it and deletes it.
- **Crash history** reads the Windows System and Application event logs.
- **Wi-Fi** reads the adapter's cached list of nearby networks. Pressing **Scan** asks the Wi-Fi adapter to listen for networks again; it connects to nothing and sends nothing to the internet. Windows may require the Location permission to show network names.
- **Startup & load** reads the startup registry keys and folders and the process list; it changes nothing.

## Device check

Device check runs only on this computer and makes no network calls. Its drive speed test writes one temporary file on the Windows drive (like Benchmark) and deletes it; everything else only reads. Its report is shown on screen and saved only if you export it; exports hide serial numbers unless you untick that option.

## Website web tools

The Rigvet website (source: [rigvet/rigvet.github.io](https://github.com/rigvet/rigvet.github.io)) has two browser tools, [Speed test & diagnostics](https://rigvet.github.io/web/speedtest/) and [PDF & formatting](https://rigvet.github.io/web/pdf-tools/). They follow the same rule as the app:

- **Speed test & diagnostics** contacts `speed.cloudflare.com` only when you press **Start** or **Look up**, and Cloudflare's resolver `cloudflare-dns.com` only when you run a DNS lookup. Your IP and approximate location come from Cloudflare's response headers; no geolocation service is used.
- **PDF & formatting** works entirely in your browser. Files and text are never uploaded. Its libraries are served from the Rigvet site itself, not from a third-party CDN.
- No analytics, cookies or trackers. The pages only remember which operating system tab you picked for the network commands (in your browser's local storage).
- The site is hosted on GitHub Pages, so GitHub sees requests for the pages like for any website.

## Telemetry

None. No analytics, no crash reporting, no usage statistics.

## Files Rigvet writes

| File | Contents |
| --- | --- |
| `settings.json` | Theme and language. The portable exe stores it next to `rigvet.exe` (or in `%APPDATA%\rigvet\` if that folder is read-only); the installed app always uses `%APPDATA%\rigvet\`. |
| `history.json` | Short summaries of the last 100 tests and tool runs: tool, target name, start and end time, result line. No logs or measurements. In `%LOCALAPPDATA%\rigvet\` (portable: next to `settings.json`). Never sent anywhere; **Clear history** deletes it. |
| `audit.log` | One line per format, flash and cleanup step, in `%LOCALAPPDATA%\rigvet\` (see Storage tools above). |
| Exported reports | Only where you save them. They contain hardware details such as disk serial numbers and machine name; review them before sharing. |

Rigvet was called aiodk up to v0.3.2. On the first start of v0.4.0 it copies the old `%APPDATA%\aiodk\` and `%LOCALAPPDATA%\aiodk\` folders to the `rigvet` folders above, on your computer only, and leaves the old folders in place.

Exported reports are never uploaded. If you attach one to a bug report, you choose what to share.
