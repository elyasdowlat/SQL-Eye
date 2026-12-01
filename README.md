# SQL Eye

SQL Eye is a local MCP server and Agent Skill for read-only inspection of Microsoft SQL Server databases. It is designed to help coding agents inspect relevant schema and small samples of data without accepting arbitrary SQL.

## What it provides

- `list_tables`: list visible user tables and views, optionally filtered by schema or name.
- `describe_table`: inspect the columns and types of one table or view.
- `read_table_rows`: read explicitly selected columns with optional parameterized equality or text-prefix filters.
- GitHub release workflow creates self-contained, single-file plugin ZIPs for Windows, Linux, and macOS (x64 and ARM64). End users download their platform archive; they do not need the .NET SDK/runtime or to compile the source.
- Every data read is a generated `SELECT`, limited to 100 rows, 12 columns, 8 filters, a 10-second command timeout, 500 characters per cell, and a 64 KiB response.
- Binary and spatial columns are not returned. Long values and large responses are truncated.
- The server has no write or arbitrary-query tool and does not send telemetry.

## Requirements

- For development/building from source: .NET 10 SDK
- For end users: a matching prebuilt SQL-Eye release for their operating system and CPU architecture; no .NET runtime is required
- Microsoft SQL Server reachable from the machine running the MCP server
- A separate SQL login or Windows identity with only the minimum required `SELECT` permissions; approved views are preferred
- A SQL Server TLS certificate trusted by the local machine

## Configure credentials locally

Set `SQL_EYE_CONNECTION_STRING` in the environment of the process that launches Codex or the MCP client. Do not put it in this repository, a chat, a client config file, or a checked-in `.env` file. Restart the client after changing the environment.

Example connection-string shape (replace values locally; this is not a real credential):

```text
Server=sql.example.internal;Database=Research;User ID=sql_eye_reader;Password=<secret>;Encrypt=True;TrustServerCertificate=False;
```

Windows integrated authentication is supported when the launching process identity has appropriate SQL Server permissions, for example:

```text
Server=sql.example.internal;Database=Research;Integrated Security=True;Encrypt=True;TrustServerCertificate=False;
```

SQL Eye forces encryption, certificate validation, read-only application intent, a five-second connection timeout, and a short command timeout. `ApplicationIntent=ReadOnly` is not a substitute for database grants. Do not turn off certificate validation to work around TLS errors; install a trusted certificate instead.

## Build and run locally

From this directory:

```powershell
dotnet restore server/SqlEye.Server.csproj --configfile NuGet.Config
dotnet build server/SqlEye.Server.csproj --configuration Release --no-restore
dotnet run --project server/SqlEye.Server.csproj --configuration Release --no-launch-profile
```

The last command starts the MCP stdio server. Its standard output is reserved for MCP protocol messages. Do not start it in a terminal and type arbitrary SQL; use an MCP client to call the tools.

## Use a prebuilt release

After creating a GitHub release by pushing a version tag such as `v0.1.0`, download the ZIP matching the user's OS and CPU architecture. Verify it against `SHA256SUMS`, then install the plugin from the extracted platform-specific folder in a local-plugin-capable host. The release archives contain the executable, plugin manifest, MCP configuration, skill, and license.

The release workflow targets `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, and `osx-arm64`. Self-contained single-file binaries include their .NET runtime, so the end user does not install .NET. Separate archives are required because self-contained binaries are specific to an OS and CPU architecture.

## Use as a local Codex plugin

This source repository includes a portable `plugin.json`, a development `mcp.json`, and the `skills/sql-eye` skill. The source `mcp.json` uses `dotnet run`, so developers need .NET 10 SDK and NuGet access. End users should install the platform-specific ZIP from GitHub Releases; its generated `mcp.json` launches the bundled self-contained executable directly.

For a manual MCP client configuration, use the equivalent stdio server command:

```text
command: dotnet
args: run --project <absolute-path-to-SQL-Eye>/server/SqlEye.Server.csproj --configuration Release --no-launch-profile --verbosity quiet
working directory: <absolute-path-to-SQL-Eye>
```

Ensure the MCP process inherits `SQL_EYE_CONNECTION_STRING` from its local environment. Never write the secret into `mcp.json`.

## Publish on GitHub

Create a new repository named `SQL-Eye`, copy the contents of this folder into its root, review the staged files for secrets and real data, then push. The repository includes an MIT license, security and contribution guidance, a build workflow, and a release workflow. To publish prebuilt archives, push a tag such as `v0.1.0`; GitHub Actions will attach six platform-specific ZIPs to the release.

## OpenAI Plugin Directory

This package uses a local stdio MCP server and requires desktop execution. OpenAI currently limits public submission of local MCP plugins to approved partners; see the [desktop-only plugin submission requirements](https://developers.openai.com/plugins/deploy/desktop-only). GitHub distribution and manual local installation do not depend on that approval. A public directory listing also does not provide users with database access: each user must configure their own local SQL identity and connection.

## License

MIT. See [LICENSE](LICENSE).
