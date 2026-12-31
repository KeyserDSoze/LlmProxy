# Administration API and MCP server

Everything Admin does is an HTTP API under `/api/admin/*`. A **management key** lets a script or an agent use it, and the same operations are offered as an MCP server on `/mcp`.

## Create a key

Admin → **API credentials** → *Administration keys (API & MCP)* → **Create administration key** (`LlmProxy.Admin`, signed in through Entra). Choose a name, the access and an expiry (1–365 days, 30 by default). The value (`lpm_…`) is shown **once**: only its hash is stored. Revoke it from the same list; revocation and expiry apply to the next request.

| Access | Can |
| --- | --- |
| `read` | every `GET`: servers, what is running, models, jobs, usage, metrics, audit, update status, key names |
| `manage` | also every change: install, start, stop, remove and publish models, servers, engines and their schedules, other programs on a server, gateway and Agent updates, inference keys, users, limits |

Management keys are separate from inference keys: an inference key cannot get this permission, and a management key is refused on `/v1`.

## What no key can do

Refused with `403`, whatever the access; do it signed in:

- read prompts, answers, summaries or content-log settings (`/api/admin/content-logs/*`);
- show a stored key value, or rotate a key (rotation returns a new value for a key somebody else holds: create one and revoke the old one);
- create, change or revoke management keys;
- show or rotate a server recovery token; move servers together (`consolidate-into`);
- point a server or runtime that has a **stored credential** at a new address without supplying a new credential (the stored one would be sent there).

Creating an inference key, or a server enrolment invitation, returns that **new** value once, as it does in Admin. Note that an agent then sees it.

## Changes need confirmation

Every change with a `manage` key must carry `X-LlmProxy-Confirm: yes`, otherwise it answers `428 confirmation_required` and says what the change does. Exceptions: connection tests, model verification, engine update checks and `/api/admin/testing/*`. This protects against mistakes, not against a hostile holder of the key: give `manage` only to what you would let change production.

**Updating the gateway through the API takes no database backup** (nor does the Admin button). Back up first (`docs/backup-restore.md`).

Every change and every refused attempt is in the audit trail with `management-key:<name>` as actor.

## API

```bash
export LLMPROXY_URL=https://<your-gateway>
export LLMPROXY_ADMIN_KEY=lpm_...

curl -s "$LLMPROXY_URL/api/admin/fleet/overview" -H "Authorization: Bearer $LLMPROXY_ADMIN_KEY"

# Update the gateway (manage key). Without the confirmation header this answers 428 and changes nothing.
curl -s -X POST "$LLMPROXY_URL/api/admin/updates" \
  -H "Authorization: Bearer $LLMPROXY_ADMIN_KEY" -H "X-LlmProxy-Confirm: yes" \
  -H "Content-Type: application/json" -d '{"version":"0.2.93"}'
```

The routes are the ones Admin uses, so they are not a separately versioned public contract: discover them with the MCP tool `list_operations`, which is built from the running gateway.

## MCP

Streamable HTTP at `https://<your-gateway>/mcp`, authenticated only with `Authorization: Bearer lpm_…` (never a browser cookie). Stateless, JSON responses; protocol `2025-03-26` to `2025-11-25`.

| Tool | Does |
| --- | --- |
| `whoami` | key name, access, expiry |
| `fleet_overview` | what runs on every server and what holds its memory |
| `list_operations` | operations this key may call, with query parameters and body fields; `search` filters |
| `admin_read` | any `GET` of the administration API |
| `admin_write` | any change (`manage` keys only); `confirm: true` only after the owner agreed to that change |

Tools call the API with the caller's own key, so the rules above apply unchanged.

OpenCode (`opencode.json`):

```json
{
  "$schema": "https://opencode.ai/config.json",
  "mcp": {
    "servers": {
      "llmproxy": {
        "type": "remote",
        "url": "https://<your-gateway>/mcp",
        "oauth": false,
        "headers": { "Authorization": "Bearer {env:LLMPROXY_ADMIN_KEY}" }
      }
    }
  }
}
```

Clients using the `mcpServers` format:

```json
{
  "mcpServers": {
    "llmproxy": {
      "type": "http",
      "url": "https://<your-gateway>/mcp",
      "headers": { "Authorization": "Bearer ${LLMPROXY_ADMIN_KEY}" }
    }
  }
}
```

Keep the key in an environment variable of the machine running the client, never in the repository.

## Deployment notes

- `/api/admin` and `/mcp` are reachable wherever the gateway is, including a public tunnel. Until a key is created they accept only Entra sign-ins. To narrow exposure, restrict both paths at the reverse proxy (for example a Cloudflare Access policy or an IP rule).
- The MCP server reaches the API on `http://127.0.0.1:<listening port>`; set `Mcp:LoopbackBaseAddress` only if the gateway does not listen there.

## Verified

Unit and in-process HTTP tests; a throwaway gateway with PostgreSQL in Production mode with Entra enabled (no real tenant) and reverse-proxy headers; the official Python MCP client, and a connection from OpenCode 2.7.0. **Not verified:** the production deployment, the public tunnel, a real Entra sign-in creating a key, and any real update or model install driven through the API.
