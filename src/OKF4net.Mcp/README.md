# OKF4net.Mcp

A local [Model Context Protocol](https://modelcontextprotocol.io) server that
exposes one OKF knowledge bundle to Claude Desktop / Claude Code (or VS Code, or
any stdio MCP client) as read/write tools — the same way an Obsidian MCP server exposes a vault.

## Install

```sh
dotnet tool install -g OKF4net.Mcp
```

This installs the `okf-mcp` command.

## Use with Claude Desktop

Add an entry to `claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "okf": {
      "command": "okf-mcp",
      "args": ["C:\\path\\to\\my-bundle"]
    }
  }
}
```

The bundle root may instead be supplied via the environment:

```json
{
  "mcpServers": {
    "okf": {
      "command": "okf-mcp",
      "env": { "OKF_BUNDLE_ROOT": "/path/to/my-bundle" }
    }
  }
}
```

The server is **read-only by default**: the write tools `okf_write_concept`,
`okf_verify`, `okf_append_log` and `okf_regenerate_indexes` are not registered
unless you set `OKF_MCP_WRITABLE=1`.

Bundle content is untrusted — it comes from files another agent or a human
contributor may have written — so an injection carried in a concept body can
only cause a persistent change if a write tool is reachable. Serving a bundle
for consultation is both the common case and the safe one, so it is what you
get for free.

`OKF_MCP_READONLY=1` is still accepted and still forces read-only. It wins over
`OKF_MCP_WRITABLE` when both are set, so an existing configuration keeps
working and keeps meaning the same thing.

> **Changed default.** Earlier versions registered the write tools unless
> `OKF_MCP_READONLY=1` was set. If you relied on that, add
> `OKF_MCP_WRITABLE=1`.

## Use with VS Code

`okf-mcp` is a plain stdio server, so VS Code (agent mode, GitHub Copilot) runs
it like any other local MCP server: only the client-side file differs. Install
the tool first (`dotnet tool install -g OKF4net.Mcp`), so that `okf-mcp` is on
the `PATH` of the machine where VS Code runs the server (for a remote or Dev
Container window, that is the remote machine).

VS Code currently reads two formats, and the file names below are the ones its
[MCP configuration reference](https://code.visualstudio.com/docs/copilot/reference/mcp-configuration)
gives. Check that page if your VS Code version differs.

**Copilot format** — a top-level `mcpServers` object, in a `.mcp.json` at the
workspace root (to share the server with the people working in the repository)
or in your personal `~/.copilot/mcp-config.json`:

```json
{
  "mcpServers": {
    "okf": {
      "type": "stdio",
      "command": "okf-mcp",
      "args": ["${workspaceFolder}/knowledge"],
      "tools": ["*"]
    }
  }
}
```

**Editor-managed format** (workspace `.vscode/mcp.json`, or the user-profile
`mcp.json` that *MCP: Open User Configuration* opens) — a top-level `servers`
object. VS Code marks this format as belonging to its deprecated Local harness,
so prefer the one above for a new setup, and keep this one for a configuration
that already uses it:

```json
{
  "servers": {
    "okf": {
      "type": "stdio",
      "command": "okf-mcp",
      "args": ["${workspaceFolder}/knowledge"]
    }
  }
}
```

In both, replace `knowledge` with the directory of your bundle (an
`s3://<bucket>[/<prefix>]` root works the same way, see below). The bundle root
may also be given as `"env": { "OKF_BUNDLE_ROOT": "..." }` instead of `args`.
You can also run *MCP: Add Server* from the Command Palette and choose
*Command (stdio)* with `okf-mcp <bundle>`.

Then open the Chat view in **agent mode**, make sure the `okf` server is started
(*MCP: List Servers*, or the tools picker of the chat input) and its tools are
ticked: `okf_read_concept`, `okf_browse`, `okf_graph`, `okf_search`,
`okf_validate_bundle`, `okf_changes_since` and the others listed under
[Tools](#tools). Ask something the bundle covers and expand the tool call in the
conversation to confirm that the answer came from it.

The server is read-only unless you set `OKF_MCP_WRITABLE=1` in the entry's
`env` (see above); `OKF_MCP_READONLY=1` still forces read-only and wins. For
consulting a bundle from the editor, leave it read-only.

## "Read first" counts per server process, not per conversation

With the write tools enabled, `okf_write_concept` refuses to rewrite a concept
that has not been read with `okf_read_concept`, and refuses the write if the
concept changed since that read. It creates a concept only once that id has been
shown absent.

The record of what has been read belongs to the **server process**. `okf-mcp`
builds one tool set, and over stdio a tool call carries nothing standard that
says which conversation it comes from. A client that serves several
conversations from one process therefore shares the record between them. This
is the case for Claude Desktop, which starts the server when the application
starts: a concept read in one chat can be rewritten from another chat that never
saw it, until the process restarts. The record keeps the 10,000 most recently
used ids.

What still holds across conversations: every rewrite is conditional on the
version that was read, so one based on an older version is refused. What does
not hold: that the model composing the write is the one that read it, so it can
replace content it has never seen.

If that matters to you:

- keep the server read-only (the default) wherever you only consult the bundle;
- in a new conversation, ask for the concept to be read before it is rewritten;
- restart the client to clear the record.

## Storage: a directory, or S3

The bundle root is either a directory path or `s3://<bucket>[/<prefix>]`. Those
are the two stores `okf-mcp` offers; a host that needs a bundle from another one
embeds `OKF4net.Agents` and passes its own `BundleHandle` instead.

Over a **directory**, the read-only default (and `OKF_MCP_READONLY=1`) is a
**tool-mode filter** — `OkfToolMode.ReadOnly` omits the four write tools from
the registered set — not a read-only provider: the underlying provider can still
write, it is simply never reached through the tools the server offers.

## Serve a bundle from S3

```json
{
  "mcpServers": {
    "okf": {
      "command": "okf-mcp",
      "args": ["s3://my-bucket/knowledge"],
      "env": { "OKF_MCP_S3_REGION": "eu-west-3", "AWS_PROFILE": "my-profile" }
    }
  }
}
```

The text after `s3://` is split at its first `/` into the bucket and the key
prefix. It is never percent-decoded.

An S3 bundle is **read-only**. Setting `OKF_MCP_WRITABLE=1` with an `s3://` root
stops the server at startup with a message, rather than serving it without the
write tools.

| Variable | Default | Meaning |
|---|---|---|
| `OKF_MCP_S3_REGION` | `AWS_REGION`, then `AWS_DEFAULT_REGION` | The Amazon S3 region. With an endpoint, the region the signature is scoped to (the `AWS_*` variables are then ignored). |
| `OKF_MCP_S3_ENDPOINT` | none | The origin of an S3-compatible store, such as `https://store.example.com`. |
| `OKF_MCP_S3_PATH_STYLE` | off | `host/bucket/key` addressing, which most compatible stores need. |
| `OKF_MCP_S3_ALLOW_HTTP` | off | Allows an `http://` endpoint. The signature and any session token then travel in clear text. |
| `OKF_MCP_S3_ANONYMOUS` | off | Reads a public bucket: no request is signed and no credential is looked for. |
| `OKF_MCP_S3_REFRESH_SECONDS` | `60` | The minimum time between two checks of the bundle for changes. |

A switch is on when its value is `1`, `true`, `yes` or `on`.

**Credentials** come from the AWS SDK's default chain, whose source is chosen
once at startup:
`AWS_ACCESS_KEY_ID`/`AWS_SECRET_ACCESS_KEY`/`AWS_SESSION_TOKEN`, a web identity
token, the profile named by `AWS_PROFILE` (or `default`) in the shared AWS files
— access keys, an assumed role, `credential_process` — and the container or
instance role. An SSO profile is read from those files when the environment holds
neither an access key nor a web identity token: run `aws sso login` first, since
the server never starts a sign-in. The server only needs to list the prefix and read its objects
(`s3:ListBucket`, `s3:GetObject`).

**When errors show.** A configuration or credential source that cannot work stops
the server at startup, with one line on stderr. No request is sent then: a wrong
bucket, a refused access or an expired session shows as an `Error:` result at the
first tool call. Tool results never name the bucket.

**Cost and freshness.** A check lists the whole prefix, one request per 1,000
objects, and happens at a tool call, at most once per interval. When the listing
changed, the bundle is read again in full. The provider's limits and the stores
it has been tested with are in the
[`OKF4net.Providers.S3` README](https://github.com/jchable/okf4net/blob/main/src/OKF4net.Providers.S3/README.md).

### Stale bundle results

If a refresh fails after the bundle has loaded, the server keeps the last copy
available. Read tool results start with the following notice in its own paragraph
while the handle is stale.

> Note: the bundle is stale. This result may reflect the last copy that loaded.

Read tools check the handle's state when returning the result. A concurrent
successful refresh can leave a result from the previous copy unmarked, and a
concurrent failed reload can mark a fresh result. The cause of the refresh failure
stays in the server's stderr log, which also records recovery. Claude Desktop
keeps stderr in the server's log file.

Hosts using `OkfContextProvider` with the same handle get the notice in their
injected context. It counts toward `TokenBudget` like other status lines, so a
small budget can leave room only for the notice. The provider checks the handle's
state during response assembly, so concurrent reloads can affect the notice in
the same way.

## Bundle resolution order

`okf-mcp` resolves its bundle root in this order:

1. The first positional argument.
2. The `OKF_BUNDLE_ROOT` environment variable.
3. **Convention discovery**: starting from the current working directory and
   walking up, the first directory that is a *marked* bundle — testing at
   each level the directory itself, then its `knowledge/` child. A marked
   bundle has a root `index.md` whose frontmatter declares `okf_version`
   (§8.1 and §12).

Discovery is deliberately strict — an unmarked bundle (no `okf_version` in
its root `index.md`) is **not** discovered, so a writable server can never
mistake an arbitrary docs directory for a bundle. Mark the bundle (add
`okf_version` to the root `index.md` frontmatter, e.g. via the OKF Claude
Code plugin's `/okf-init`) or use an explicit root.

Note for Claude Desktop: Desktop spawns servers with an unrelated working
directory, so discovery does not apply there — keep the positional argument
or `OKF_BUNDLE_ROOT` in `claude_desktop_config.json`.

## Tools

`okf_read_concept`, `okf_browse`, `okf_graph`, `okf_search`, `okf_audit`,
`okf_write_concept`, `okf_verify`, `okf_append_log`, `okf_regenerate_indexes`,
`okf_validate_bundle`, `okf_changes_since`, `okf_get_computation`.

Each is the corresponding `OkfBundleTools` operation, so the same OKF behaviour,
path-safety, and locking apply unchanged — including each write tool's exact
validation level, which differs per tool: producer-grade (non-empty `type`,
`title`, `description`) for `okf_write_concept`; concept eligibility (§3.2, a
non-empty `type`) for `okf_verify`, deliberately, so a concept missing a
`description` can still be reviewed; `okf_append_log` validates only its own
`kind`/`text` arguments, not any concept document; and `okf_regenerate_indexes`
performs no document validation at all — it only rebuilds `index.md` listings
from what is already on disk.

That's eight tools by default (the read-only ones above), or twelve when
`OKF_MCP_WRITABLE=1` adds the four write tools.
`okf_get_computation` reads a §10 attested-computation concept's contract and
sanctioned computation source — read-only, no attestation runtime needed.
`okf_audit` reads the bundle's trust/freshness/lifecycle signals — also
read-only. `okf_verify` records a `{by, at}` review stamp (§5.2) in a named
concept's `verified` list. If the whole trimmed input matches an existing
concept ID, the tool verifies that concept alone. Otherwise it splits on commas
and newlines and trims each ID. Pass an ID containing a comma by itself.
The review is a dated declaration. See the project
README's `okf verify` section for what it does and doesn't guarantee. The
thirteenth `OkfBundleTools` tool, `okf_run_computation`, is **not** exposed
by this server: it only appears in `GetTools()` when the tool set is
constructed with an `OKF4net.Attestation` `AttestationOrchestrator` wired in,
and this server starts `OkfBundleTools` with no orchestrator (it wires no
host-specific binder/executor/attester runtime). Embed `OKF4net.Agents`
directly if you need `okf_run_computation`.

## License

OKF4net, `okf-mcp` included, is LGPL-3.0-or-later (see `NOTICE`). As a .NET
tool, the package also carries the third-party packages it depends on, each
under its own license: they are listed in `THIRD-PARTY-NOTICES.md`, with their
license texts and notices in `third-party-licenses/`, both in the package.
