# LAN & Internet Setup

EasyChat connects peers **directly** without any central server, relay cloud, or VPN tunnel.

## Ports & Protocols Used

| Protocol | Port | Scope | Purpose |
| --- | --- | --- | --- |
| **TCP** | `10000` *(configurable)* | LAN & Internet | Chat messages, typing indicators, ECDH handshakes, `Ping`/`Pong` keep-alives, and chunked file transfers |
| **UDP** | `10001` | LAN only | Broadcasts and listens for Workgroup peer discovery beacons |
| **UDP** | `1900` | LAN only | SSDP `M-SEARCH` to discover your router's UPnP IGD service |

---

## Using EasyChat on a Local Network (LAN)

1. Launch EasyChat on two or more computers on the same Wi-Fi/Ethernet network.
2. When Windows Defender Firewall prompts on first launch, allow access on **Private networks**.
3. Make sure both computers use the same **Workgroup / Room** in **Settings** (default: `WORKGROUP`).
4. Peers appear automatically in the top dropdown within a few seconds (or click **Refresh** to ping immediately).

---

## Using EasyChat Over the Internet

For two peers on different networks to connect directly over TCP:

1. **At least one peer** must have an inbound TCP port reachable from the Internet (default `10000`):
   - **Automatic (UPnP)**: Keep **Enable Internet access (UPnP auto port-forward)** checked in **Settings**. EasyChat automatically asks your router to forward TCP `10000`.
   - **Manual Router Port Forwarding**: If your router has UPnP disabled, log into your router's admin page and forward external **TCP `10000`** to your computer's local IPv4 address.
   - *(Note: If your ISP uses Carrier-Grade NAT / CGNAT, inbound connections to your home IP may be blocked by the ISP—in that case, have the peer with a non-CGNAT connection host the inbound port, and connect outbound to them.)*
2. Click **Internet / IP** in the top bar and click **Copy Internet Invite** to copy your `easychat://<host>:<port>?group=<ROOM>` link (or set a **Public Hostname / DDNS** in **Settings**).
3. Your friend opens **Internet / IP**, pastes the `easychat://` link (or `IP:port`), and clicks **Add & Connect**. Once connected, chat and file sharing work **bidirectionally** over that same TCP session.
