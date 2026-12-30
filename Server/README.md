# Relay server

Browsers can't open the TCP connections Hybrid Animals uses for multiplayer. This relay accepts a WebSocket from the browser, opens the TCP connection for it, and passes the game's data through. Game servers always see exactly what the original game would send.

- Players can only reach the friend server, and addresses the friend server has just sent them.
- Private addresses, ports below 1024 and the server's own IPs are always refused.
- Large chunks are never refused. When a browser falls behind, the relay pauses until it catches up.
- Packed items, which carry their own icon, texture and mesh, are sent as small references. Each different part is stored once as a file that browsers download and keep.
- Chat, logins, join codes and player addresses are never logged.

## Run it locally

```sh
cargo run --release
```

It listens on `127.0.0.1:8002`. When the game is opened from `http://localhost:8001`, it connects there by itself.

To also try packed item files, start it with `HA_RELAY_PARTS_DIR=target/parts`. Nothing has to serve them locally: if a browser can't download a file, the relay sends it.

## Tests

```sh
cargo test
cargo test --release -- --ignored --nocapture load   # 500 players for 20 seconds
```

## Settings

All settings are environment variables. Times are in seconds.

| Variable | Default | |
|---|---|---|
| `HA_RELAY_LISTEN` | `127.0.0.1:8002` | Where nginx reaches the relay. Keep it on `127.0.0.1` |
| `HA_RELAY_ORIGINS` | `http://localhost:8001,http://127.0.0.1:8001` | Websites that may use the relay |
| `HA_RELAY_BLOCKED_IPS` | none | Addresses to never connect to. Put the server's own public IPs here |
| `HA_RELAY_FRIEND_SERVER` | `hamp.erisws.com:7002` | |
| `HA_RELAY_PARTS_DIR` | none | Where to keep parts of packed items. Without it, items are sent the original way |
| `HA_RELAY_PARTS_URL` | `/parts/` | Where browsers download them |
| `HA_RELAY_PARTS_MAX_MB` | `2048` | When it's full, new parts are sent the original way |
| `HA_RELAY_PARTS_DAYS` | `7` | Delete parts nobody has used for this long. At least 1 |
| `HA_RELAY_MAX_CONNECTIONS` | `600` | A player in a world uses 2, plus a few short ones for pings |
| `HA_RELAY_MAX_CONNECTIONS_PER_IP` | `32` | |
| `HA_RELAY_HANDSHAKE_TIMEOUT` | `10` | |
| `HA_RELAY_CONNECT_TIMEOUT` | `7` | |
| `HA_RELAY_GRANT_LIFETIME` | `60` | How long an address from the friend server can be used |
| `HA_RELAY_DEAD_AFTER` | `120` | Drop browsers that stop answering |

## Set it up on a server

Build on your own computer. The result is one file that runs on any 64-bit x86 Linux:

```sh
rustup target add x86_64-unknown-linux-musl
cargo build --release --target x86_64-unknown-linux-musl
```

Copy `target/x86_64-unknown-linux-musl/release/ha-relay` and the `deploy` folder to the server, then run there as root:

```sh
useradd --system --no-create-home --shell /usr/sbin/nologin ha-relay
install -m 755 ha-relay /usr/local/bin/
install -m 644 deploy/ha-relay.env /etc/ha-relay.env   # then edit it
install -m 644 deploy/ha-relay.service /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now ha-relay
```

**nginx:** copy `deploy/nginx-limits.conf` to `/etc/nginx/conf.d/ha-relay.conf`, and put the contents of `deploy/nginx-location.conf` in the site's `server` block. Then run `nginx -t && systemctl reload nginx`. The relay must be on the same domain as the game, at `/relay`.

**Packed item files:** they are kept in `/var/lib/ha-relay/parts`, and nginx serves them at `/parts/`. Only the relay can add files, and only well-formed PNGs of up to 1024×1024 and meshes. To remove a file for good, add its name to `/var/lib/ha-relay/parts/blocked.txt`, one per line. It's deleted within 10 minutes, and items using it are sent the original way. To use a CDN on another domain, set `HA_RELAY_PARTS_URL` to its address and allow the game's domain with an `Access-Control-Allow-Origin` header.

**Firewall (optional):** the relay already refuses mail ports, private networks and the server's own IPs. `deploy/ha-relay.nft` enforces the same thing outside the relay, as a backup in case the relay has a bug. It only affects the relay's own Linux account. To use it, load it with `nft -f`, and include it from your nftables config so it survives a restart. It uses its own table and doesn't change other rules.

To update, replace `/usr/local/bin/ha-relay` and run `systemctl restart ha-relay`. This disconnects everyone who is playing.
