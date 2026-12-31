# Other programs on a server

A server often runs things LlmProxy did not start: an old llama.cpp or Ollama service, a container of another application, a script left in a terminal. **What's running** (Admin → What's running) lists them per server and can stop them.

## What is listed

Everything outside LlmProxy's own model containers that holds at least 0.1 GiB (host and GPU memory) **or listens on an address other machines can reach**:

| Kind | Stop | Not at boot | Bring back |
|---|---|---|---|
| System service, user service | `systemctl stop` | `systemctl disable` | enable and start |
| Container | `docker stop` | restart policy `no` | previous policy and start |
| Process started by hand or by a session | `SIGTERM` | not possible | not possible |

For each one: the programs, the user, memory, open TCP ports (marked *network* or *this server only*) and whether it starts at boot. Command lines are never read or shown: they can carry tokens.

Nothing is deleted. What was stopped from Admin is kept in the Agent's `stopped-workloads.json` and offered under **Stopped from here**.

## What cannot be stopped

The Agent refuses, whoever asks: LlmProxy's own services, Docker and containerd; SSH, network, firewall, VPN, tunnel and name discovery (Avahi); systemd's own units, the desktop session and NVIDIA services; `cloudflared` and `tailscale` containers, and containers of a Compose project whose name contains `llmproxy` (a gateway on the same host, with its database). The list is in `HostWorkloadProtection` (`src/LlmProxy.NodeAgent/HostWorkloads.cs`). Anything else is the administrator's call: stopping it takes it away from whoever uses it, including people calling it directly and bypassing LlmProxy.

Limits: a process started by `cron` belongs to `cron.service` and is protected with it; a disabled service can still be started by another unit that requires it; only TCP ports are shown; ports published by Docker for stopped containers are not listed.

## API

```http
GET  /api/admin/host-workloads/nodes/{nodeId}
POST /api/admin/host-workloads/nodes/{nodeId}/stop     {"key":"service:ollama.service","disableAtBoot":true}
POST /api/admin/host-workloads/nodes/{nodeId}/restore  {"key":"service:ollama.service"}
```

Reads need `AdminRead`, changes `AdminWrite`; every change is audited (`host.workload.stop`, `host.workload.restore`). A `manage` management key may stop and restore, with `X-LlmProxy-Confirm: yes`. Only an entry the Agent has just listed can be stopped: the key is looked up again at that moment, and a process key includes its start time, so a reused PID is not stopped.

The server's Agent must be a release that includes this; with an older one the page shows the memory list only.

## Verified

With a real systemd in an unprivileged container: listing, stop with disable and restore of a system service and a user service, stop of a process started by hand, refusal of the Agent's own service. Containers with a Docker test double. **Not verified:** a DGX Spark.
