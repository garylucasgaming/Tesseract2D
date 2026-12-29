# PunchServer (NAT punch introducer)

Small console app that runs `LiteNetLibTransport.StartNatPunchServer(port)` so
ArenaShooter hosts and clients can find each other without port-forwarding the
game port (UDP 27015). Only the punch port (UDP **27016** by default) needs to
be reachable from the internet.

## Run from source

```powershell
dotnet run --project tools/punch/PunchServer -- --port 27016
```

Stop with Ctrl+C (or kill the process).

## Co-located punch server: `--advertise-host`

When the punch server runs on the **host's own LAN** (for example on the same
router/machine as the game host), the host's registration packet arrives from a
private LAN address (RFC1918/loopback/link-local), so the punch server would
otherwise record and introduce the host using that non-routable address. Remote
clients then try to punch toward `192.168.x.x` and fail with "NAT punch failed".

Pass the host's **true public game endpoint** so introductions advertise that
address instead:

```powershell
dotnet run --project tools/punch/PunchServer -- --port 27016 --advertise-host 70.54.48.153:27015
# or with the published exe:
D:\Temp\opencode\PunchServer\PunchServer.exe --port 27016 --advertise-host 70.54.48.153:27015
```

What it does:

- Only **host** registrations whose observed source IP is private/loopback/link-local
  get their public endpoint replaced by `--advertise-host` in introductions sent to
  clients. Client endpoints are never substituted.
- The host's internal endpoint is kept as-is, and the host's own introduction
  packet is still sent to its observed source endpoint (so the LAN host does not
  need router hairpinning to receive it).
- If the host is reachable from the internet directly (punch server on a public
  machine), the observed source is already public and no substitution happens.

Where to get the value:

- **IP**: the router's WAN IPv4 — get it through UPnP `GetExternalIPAddress`
  (`upnp.ps1`, or `curl https://api.ipify.org`).
- **Port**: the **game port** from the host project's manifest
  (`Multiplayer.Port`, e.g. `27015` for ArenaShooter), **not** the punch port
  `27016`. The router/UPnP must forward that UDP port to the host machine (for
  example `upnp.ps1 -Action add -ExternalPort 27015 -InternalPort 27015 -InternalClient 192.168.2.36 -Protocol UDP`).

The log confirms the substitution when a client requests an introduction:

```
[NatPunch] Introduction sent for token '...': host 192.168.2.36:27015/70.54.48.153:27015 <-> client ... (host public substituted for private source 192.168.2.36:27015; host packet sent to 192.168.2.36:27015)
```

## Publish a single exe

```powershell
dotnet publish tools/punch/PunchServer/PunchServer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o D:\Temp\opencode\PunchServer
D:\Temp\opencode\PunchServer\PunchServer.exe --port 27016
```

## Logs

The transport logs at INFO (forwarded to console by the app):

- `[NatPunch] Host token '<key>' registered: internal <ip:port>, external <ip:port>`
- `[NatPunch] Client punch request for token '<key>' from <ip:port> ...`
- `[NatPunch] Introduction sent for token '<key>': host <internal>/<public> <-> client <local>/<remote>`
  (with `--advertise-host`, private host registrations show the substituted public endpoint)
- `[NatPunch] No live host registered for token '<key>' ...`

The punch server address is configured on both game machines in
`Content/ProjectManifest.db` → `Multiplayer.PunchServerAddress` (host:port).
The join code never carries the punch server address.
