# Fleet Tracker — offline-first vehicle tracking

A sideloaded Android APK plus a self-hosted backend. The phone records every
position locally and sends it when it can; the dashboard shows exactly where
tracking was lost instead of pretending the vehicle was followed.

```
phone (Kotlin APK)                     server (C# / ASP.NET Core)
  GPS ──► SQLite buffer ──► POST /api/fixes ──► SQLite ──► WebSocket ──► dashboard
              │                        ▲
              └──► SMS fallback ──► /api/sms/inbound (gateway webhook)
```

## What is in here

| Path | What it is |
|---|---|
| `server/` | ASP.NET Core 8 minimal API + dashboard (`wwwroot/index.html`) |
| `app/` | Android app, Kotlin, no Compose, no Mappls dependency to build |
| `sim/` | Shell script that fakes a phone, including an outage |

## 1. Run the server

Requires the .NET 8 SDK.

```bash
cd server
dotnet run -- --selftest     # checks distance, geofence, gaps, idempotency
dotnet run                   # starts on http://0.0.0.0:5080
```

Open <http://localhost:5080> for the dashboard.

Config lives in `appsettings.json`:

| Key | Default | Meaning |
|---|---|---|
| `ListenUrl` | `http://0.0.0.0:5080` | Bind address; `0.0.0.0` lets phones on your LAN reach it |
| `DbPath` | `tracker.db` | SQLite file, created on first run |
| `GapThresholdMs` | `180000` | Silence longer than this splits the trail and is drawn dashed |
| `StaleAfterMs` | `300000` | A device with no fix for this long shows as offline |

## 2. Fake a phone before you have one

```bash
chmod +x sim/simulate.sh
./sim/simulate.sh http://localhost:5080
```

It enrols, sends a few points, goes quiet for a simulated 20-minute outage, then
flushes the backlog and replays it. Check two things on the dashboard: the trail
is **dashed** across the outage, and the replay reports duplicates instead of
adding points.

## 3. Build the APK

Open `app/` in Android Studio (Hedgehog or newer, JDK 17), let Gradle sync, then:

```bash
cd app
./gradlew assembleDebug      # fast build for testing
./gradlew assembleRelease    # the APK you distribute
```

Output: `app/app/build/outputs/apk/release/app-release.apk`

`assembleRelease` is signed with the debug key so it installs immediately. Before
you distribute, create your own keystore and point `signingConfig` at it:

```bash
keytool -genkeypair -v -keystore tracker-release.jks \
  -keyalg RSA -keysize 2048 -validity 10000 -alias tracker
```

**Back that file up.** A different key cannot install over an existing app, and an
uninstall deletes the offline buffer with every unsent point on that phone.

## 4. Set up the phone

1. Install the APK (`adb install -r app-release.apk`, or copy it to the phone).
2. Open the app, enter the server URL — `http://192.168.1.10:5080` on your LAN.
3. Enter the vehicle or driver name, tap **Enrol this device**.
4. Tap **Grant permissions** twice: the second prompt is background location and
   Android will not offer it until foreground location is granted.
5. Tap **Allow background running** — this opens the battery optimisation
   exemption dialog.
6. Tap **Start tracking**.

The status panel is the support screen: it shows permission health, buffer depth
and whether the battery exemption is in place. If tracking "stops by itself" on a
Xiaomi, Oppo or Vivo phone, that last line is why.

## 5. Prove the offline behaviour

1. Start tracking, drive or walk for a minute.
2. Turn on airplane mode.
3. Keep moving for five minutes.
4. Turn airplane mode off.

The buffered points upload in one batch and the dashboard fills in the trail. The
segment before and after the outage is joined by a dashed line labelled with the
time tracking resumed.

With mobile data off but cell signal present and an SMS gateway number set, the
app sends a compact `V1|device|ts|lat|lon|speed|bearing` message instead. Point
your gateway (MSG91, Kaleyra, Exotel) at `POST /api/sms/inbound`.

## 6. Mappls

The map is the only Mappls-touching part, and it is deliberately isolated in
`wwwroot/index.html`. It currently draws OpenStreetMap tiles so the project runs
without any key. To switch to Mappls, replace the `L.tileLayer(...)` call with the
Mappls Maps JS SDK, or point it at a Mappls raster tile URL. Markers and polylines
are provider-neutral.

If you also want Mappls InTouch (their telematics backend) in parallel, add the
InTouch Android SDK to `app/app/build.gradle.kts` and call `InTouch.startTracking()`
alongside the local service. Note that InTouch SDKs exist for Android, iOS and Web
only, and their REST APIs are read-and-manage — device positions enter InTouch
through that SDK, not through a public push endpoint.

## API

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/devices` | Enrol; returns `deviceId` + `token` |
| `GET` | `/api/devices` | Live list with `ageSec` and `stale` |
| `POST` | `/api/fixes` | Batched ingest, idempotent on `(deviceId, ts)` |
| `GET` | `/api/devices/{id}/trail?minutes=180` | Trail split into segments with `precededByGap` |
| `GET`/`POST` | `/api/geofences` | List or create polygon geofences |
| `GET` | `/api/events` | Geofence enter/exit history |
| `POST` | `/api/sms/inbound` | Gateway webhook for SMS fallback |
| `GET` | `/api/app/latest` | APK version manifest for the updater |
| `WS` | `/ws` | Live fixes and events |

## Before this goes near real vehicles

- **Auth on the dashboard.** There is none. Put it behind a reverse proxy with
  authentication, or add JWT/ASP.NET Identity.
- **HTTPS.** `usesCleartextTraffic` is on for LAN testing; turn it off and serve
  over TLS in production.
- **SMS webhook secret.** `/api/sms/inbound` trusts whoever calls it. Add a shared
  secret header or an IP allowlist for your gateway.
- **Postgres.** SQLite is fine to a few dozen vehicles. Move to Postgres + PostGIS
  and keep the same schema shape when you outgrow it.
- **Device clock.** Fixes are ordered by the phone's clock. If a device has a
  badly wrong clock, order by server receipt time as well and reconcile.
- **Consent.** Tracking an employee's phone in India needs documented consent
  under the DPDP Act 2023 — purpose, work hours, a visible notification, and an
  off switch. The app shows a permanent notification for this reason.

build 2026-12-11.1


currently in IPV4 ,may need to swift to Ipv6
