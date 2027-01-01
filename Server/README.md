# Relay server

Browsers can't open the TCP connections Hybrid Animals uses for multiplayer. This relay accepts a WebSocket from the browser, opens the TCP connection for it, and passes the game's data through. Game servers always see exactly what the original game would send.

- Players can only reach the friend server, and addresses the friend server has just sent them.
- Private addresses, ports below 1024 and the server's own IPs are always refused.
- Large chunks are never refused. When a browser falls behind, the relay pauses until it catches up.
- Packed items, which carry their own icon, texture and mesh, are sent as small references. Each different part is stored once as a file that browsers download and keep.
- Mods can read a few listed websites through the relay when the browser blocks them. Only HTTPS, `GET` and `HEAD` work, and cookies and logins are never passed on.
- Chat, login codes and join codes are never logged. Player names and addresses are only logged if you turn on the [activity log](#activity-log).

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
| `HA_RELAY_FETCH_SITES` | `*.erisws.com` | Websites that mods may read, separated by commas. `*.example.com` stands for everything below `example.com`, but not `example.com` itself. Empty turns it off |
| `HA_RELAY_FETCH_MAX_MB` | `32` | The largest file |
| `HA_RELAY_FETCH_PER_MINUTE` | `300` | Requests per player |
| `HA_RELAY_ACTIVITY_DIR` | none | Where to keep the [activity log](#activity-log). Without it, there is none |
| `HA_RELAY_MAX_CONNECTIONS` | `600` | A player in a world uses 2, plus a few short ones for pings |
| `HA_RELAY_MAX_CONNECTIONS_PER_IP` | `32` | |
| `HA_RELAY_HANDSHAKE_TIMEOUT` | `10` | |
| `HA_RELAY_CONNECT_TIMEOUT` | `7` | |
| `HA_RELAY_GRANT_LIFETIME` | `60` | How long an address from the friend server can be used |
| `HA_RELAY_DEAD_AFTER` | `120` | Drop browsers that stop answering |

## Activity log

To see how multiplayer is used, set `HA_RELAY_ACTIVITY_DIR`, for example to `/var/lib/ha-relay/activity`. The relay then writes one file per day, with one JSON object per line, for each of these events: `browser-connected`, `upstream-connected`, `account-authenticated`, `server-joined`, `server-left` and `browser-disconnected`.

They include the player's IP address and account name, the server's address and name, and how long the player stayed. This is personal data: tell your players about it in your privacy policy. Only root and the relay can read the files. They are never deleted automatically.

## Set it up on a server

Build on your own computer, which needs a C compiler such as `gcc`. The result is one file that runs on any 64-bit x86 Linux:

```sh
rustup target add x86_64-unknown-linux-musl
CC_x86_64_unknown_linux_musl=gcc cargo build --release --target x86_64-unknown-linux-musl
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

**Game files:** make the two folders the game is served from, and copy the contents of `Builds/WebGL` into `game`:

```sh
mkdir -p /srv/hybrid-animals/game /srv/hybrid-animals/public
```

**nginx:** copy `deploy/nginx-limits.conf` to `/etc/nginx/conf.d/ha-relay.conf`, and put the contents of `deploy/nginx-game.conf` and `deploy/nginx-location.conf` in the site's `server` block. If that block already has a `root` or a `location /`, remove them. Then run `nginx -t && systemctl reload nginx`. The relay must be on the same domain as the game, at `/relay`.

**Packed item files:** they are kept in `/var/lib/ha-relay/parts`, and nginx serves them at `/parts/`. Only the relay can add files, and only well-formed PNGs of up to 1024×1024 and meshes. To remove a file for good, add its name to `/var/lib/ha-relay/parts/blocked.txt`, one per line. It's deleted within 10 minutes, and items using it are sent the original way. To use a CDN on another domain, set `HA_RELAY_PARTS_URL` to its address and allow the game's domain with an `Access-Control-Allow-Origin` header.

**CDN (optional, for the modded game):** put the contents of `deploy/nginx-cdn.conf` in the same `server` block, and copy `deploy/nginx-cdn-proxy.conf` to `/etc/nginx/snippets/ha-cdn.conf`. Mods from HAModHelper's registry and the .NET runtime then get an expiry of 30 days. The list of mods and HAModHelper's version get 5 minutes, so new ones still show up quickly.

**Firewall (optional):** the relay already refuses mail ports, private networks and the server's own IPs. `deploy/ha-relay.nft` enforces the same thing outside the relay, as a backup in case the relay has a bug. It only affects the relay's own Linux account. To use it, load it with `nft -f`, and include it from your nftables config so it survives a restart. It uses its own table and doesn't change other rules.

## Your own files

Anything in `/srv/hybrid-animals/public` is served from the root of the site, and replaces the game's file with the same path. Updating the game never touches this folder, and changes show up without restarting anything.

| File in `public` | Result |
|---|---|
| `robots.txt`, `sitemap.xml`, `llms.txt` | Added at `/robots.txt` and so on |
| `about/index.html` | A new page at `/about` |
| `style.css` | Replaces the game's `style.css` |
| `index.html` | Replaces the game's page |

To change the title, description or text of the game's page, copy `index.html` from `game` to `public` and edit the copy. Keep the canvas, the `load-status` element and the scripts. After updating the game, check if its `index.html` changed, and make the same change in your copy.

`/relay` and packed item files can't be replaced, and hidden files are never served, except in `.well-known`.

## Update

For the game, replace the contents of `/srv/hybrid-animals/game`. For the relay, replace `/usr/local/bin/ha-relay` and run `systemctl restart ha-relay`. This disconnects everyone who is playing.
