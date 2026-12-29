# Native P2P Networking Plan (v2)

> Status: **Implemented** per phase (2026-12-21) — Phases 1–4 landed: engine UPnP/IGD
> client (`Engine.Networking/Upnp/`), host-flow integration (`MultiplayerLauncher` /
> `HostingInfo`), LAN discovery (`Engine.Networking/Discovery/`), and template/docs polish
> (ArenaShooter README + lobby status copy). Live-router verification remains manual.
> This document supersedes
> [Networking-Plan.md](Networking-Plan.md) as the *connection-UX* design for internet
> and LAN play; that document remains the record of the replication/session/RPC stack,
> which is unaffected by this plan.

## Why a successor plan

The 2026-12-21/22 live internet playtest (host in one US state, client in another) validated
the replication/session stack end-to-end but failed at connection establishment:

| Attempt | Result | Root cause |
|---|---|---|
| Room code (NAT punch) | `NAT punch failed` | Punch introductions carried the host's **LAN** address as its public endpoint (punch server co-located with host; fixed later via `--advertise-host`) |
| Direct IP, port not forwarded | `Couldn't reach host` | UDP 27015 was never port-forwarded |
| Direct IP, port forwarded via UPnP | **worked** | Static mapping is deterministic — no NAT-type dependence |
| Punch retry with `--advertise-host` fix | Handshake completed on the host side; client still failed | Client-side symmetric NAT (probable) — hole-punching is probabilistic by design |

Conclusion: hole-punching as a **primary** connection mechanism fights the project's
connection philosophy ("it shouldn't be this complicated for people to connect"). A
statically-mapped port needs no punching at all — which is why the direct-IP attempt
was the only deterministic path observed all night.

## Goal

Peer-to-peer connection with no third-party service and no network homework:

- **Host experience:** click Host → done. The engine opens its own router mapping and
  produces a shareable code containing a genuinely routable address.
- **Joiner experience:** type/paste one code → join. Or pick the host from a LAN list.
- **Failure experience:** plain-language status ("your router/ISP prevented automatic
  hosting") with a manual fallback — never NAT vocabulary, never a crash, never a
  handshake that "might" work.

## Decisions made

| Decision | Choice | Rationale |
|---|---|---|
| Primary internet path | **UPnP auto-hosting + direct connect** | The engine maps its own game port via IGD/UPnP and learns the router's real external IP (`GetExternalIPAddress`) — no punch server, no IP-lookup service, no manual forwarding. A statically-mapped port works for every joiner NAT type. Proven live: UPnP add/delete and external-IP query succeeded on the test router (Giga Hub 4000E, `WANPPPConnection:1`); direct connect through the mapping succeeded. |
| Room codes | Keep `JoinCode` IP mode (v1), now encoding the **UPnP external endpoint** | The v1 format was correct; tonight's failure was that it encoded the host's LAN address. UPnP fixes that at the source. |
| Punch machinery | **Demoted** to an opt-in tool (`tools/punch/PunchServer`), removed from the default UX | Punching remains the only mechanism when no mapping can be created, but it is probabilistic and must never be the advertised path. Keep the code; stop asking anyone to run it. |
| LAN play | **Discovery beacon + server browser** (new) | Broadcast beacon from hosting games; lobby lists them. Zero codes, zero config, small engine addition. |
| Relay service | **Deferred** | Only needed for CGNAT hosts. Build when a real user exists; do not pre-build infrastructure. |
| Steam | **Deferred, not ruled out** | `SteamTransport` (Facepunch.Steamworks) remains the industry-standard answer for internet play; revisit when a Steam App ID exists. This plan must not depend on it. |

## Architecture

### 1. Engine UPnP/IGD client — `Engine.Networking/Upnp/`

New folder in `Engine.Networking` (project already references only `Engine.Core`; uses
`System.Net.Sockets.UdpClient` for SSDP discovery and `HttpClient` for SOAP — no new
dependencies):

```
Engine.Networking/Upnp/
  UpnpGatewayClient.cs    Discover(), GetExternalIPAddress(), AddUdpMapping(port, leaseSeconds),
                          DeleteUdpMapping(port), TryGetMappingInfo(port) — all async, cancellable
  SsdpDiscovery.cs        SSDP M-SEARCH for urn:schemas-upnp-org:device:InternetGatewayDevice
  IgSoap.cs               minimal SOAP envelope builder/parser (AddPortMapping / DeletePortMapping /
                          GetExternalIPAddress / GetGenericPortMappingEntry)
  UpnpMapLease.cs         renewal loop (refresh < lease) + safe shutdown delete
```

Behavior rules:

- **Non-blocking, opportunistic:** hosting never stalls waiting for the router; the
  mapping attempt runs with a short timeout and reports its outcome through the same
  status-channel pattern the lobby already uses.
- **Short leases, always cleaned up:** mappings use a bounded lease that the host renews
  while the session lives; `DeleteUdpMapping` runs on host shutdown/leave. A crashed
  process at worst leaves a mapping that expires — never a permanent open port.
- **No mutation of other mappings:** the client only touches the mapping for its own port.

### 2. Host flow integration — `MultiplayerLauncher` / `NetworkSession`

`MultiplayerLauncher.Host` gains an automatic pre-step:

1. `Discover` gateway (≤2 s) → if found: `GetExternalIPAddress` + `AddUdpMapping(Port, lease)`.
2. Outcomes feed the existing lobby status line:
   - mapped + external IP known → *"Hosting — share the room code"*; code payload is
     `external-ip:Port`.
   - gateway found but mapping refused → *"Your router blocked automatic hosting — forward
     UDP <Port> once, or play on LAN"* (manual fallback documented; `tools/punch` remains
     for advanced users).
   - external IP is CGNAT (`100.64.0.0/10`) or mapping-not-verifiable → *"Your ISP prevents
     direct hosting"* (the one case that genuinely needs a relay/VPN).
3. `NetworkSession`/`GameHost` shutdown path deletes the mapping (deferred outside Update —
   keep the `GameRuntime` snapshot-iteration guarantee added in the playtest fixes).

The `NatPunch`/`PunchServerAddress` manifest fields stay valid (the opt-in tool still
reads them) but the default flow no longer requires or mentions them.

### 3. LAN discovery beacon — `Engine.Networking/Discovery/`

```
Engine.Networking/Discovery/
  DiscoveryBeacon.cs       host-side: broadcast announce (name, player count, port) every ~2 s
  DiscoveryBrowser.cs      client-side: listen, dedupe, expiring entry list
```

- Template lobby gains a small "LAN games" list populated by `DiscoveryBrowser`
  (one-click join; entry shows the host's player name/count from `ArenaNetRuntime`).
- Payload versioned; filtered by game/port so other engines' traffic is ignored.

### 4. Template changes (ArenaShooter)

- `LobbyMenu`: punch flow replaced by the UPnP flow above; punch stays reachable only via
  the advanced path (manifest `NatPunch: true` + running `tools/punch`), no longer
  mentioned in status lines.
- Lobby scene: add the LAN browser list (LevelDesign §6 layout gets a section for it).
- README: two documented paths (code-over-internet, one-click LAN) + the manual
  port-forward fallback; punch server demoted to an appendix.

## Phases

1. **Engine UPnP client** — `UpnpGatewayClient` + SSDP/SOAP, with a fake IGD test server
   (loopback HTTP + SSDP responder) so `Engine.Tests` covers discover/external-ip/add/delete
   without a real router. Live-router verification stays manual (already proven 2026-12-21).
2. **Host flow integration** — `MultiplayerLauncher.Host` mapping step, status outcomes,
   shutdown deletion, `MultiplayerLauncherTests` extensions; template lobby rewired
   (code carries the external endpoint).
3. **LAN discovery** — beacon/browser + template server-browser list + tests (two headless
   hosts on loopback: browser sees both; stops seeing them after shutdown).
4. **Template/docs polish** — lobby status copy, README, this document's status line flips
   to Implemented per phase, `docs/00-status-and-scope.md` networking entry updated.

## Risks

| Risk | Mitigation |
|---|---|
| Router has UPnP disabled | Plain status + one-time manual forward guide; LAN discovery unaffected. |
| CGNAT / no real public IP | Detected (100.64/10 or unverifiable mapping); honest message; relay stays a documented future option. |
| Double NAT (two routers) | Mapping succeeds on the inner router but is unreachable — same detection as CGNAT (verify by attempting a self-connect from a separate socket path where possible; otherwise warn conservatively). |
| Mapping lease expiry mid-session | Renewal loop at ~½ lease; renewal failure downgrades to the "blocked" status without dropping the session. |
| Security exposure | Shortest practical lease, delete on shutdown, only the game port ever mapped, never bulk-mapped. |
| Firewall prompt on first run | Windows Firewall rules already exist for the template exe (verified 2026-12-21); document the one-click allow for new builds. |

## Explicitly retired from the default path

- `tools/punch/PunchServer` and `JoinCode` punch mode (v2) remain in the codebase as
  opt-in tools, but no template, README, or status line sends anyone to them by default.
- The `--advertise-host` substitution fix (2026-12-22) stays — it makes the punch tool
  usable when someone does need it.
