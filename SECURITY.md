# Security policy

## Supported versions

Only the latest released version is supported. Please upgrade before reporting a security issue.

## Reporting a vulnerability

Do not post database credentials, private data, or an exploitable vulnerability in a public issue. Contact the repository owner privately through GitHub Security Advisories after this project is published. Include affected versions and a minimal reproduction with synthetic data.

## Security boundaries

- SQL Eye is a local stdio MCP server. It reads `SQL_EYE_CONNECTION_STRING` from its process environment and has no hosted credential store or telemetry.
- The server generates bounded `SELECT` statements from catalog-verified SQL Server table/view and column names. It does not accept or execute arbitrary SQL.
- Use a dedicated SQL identity with only the minimum `SELECT` grants needed, preferably on approved views and a non-production or sanitized database.
- `ApplicationIntent=ReadOnly` is a connection hint, not an authorization boundary. SQL Server permissions are the effective boundary.
- The MCP client receives selected query results. Do not connect databases containing data that should not be shared with that client/model.
- Encryption and server-certificate validation are required. Install a certificate trusted by the machine rather than disabling validation.
- Never commit `.env`, connection strings, SQL credentials, database exports, or real user data.
