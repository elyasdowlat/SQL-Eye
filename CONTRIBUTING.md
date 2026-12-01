# Contributing

1. Create a branch for your change.
2. Keep SQL access read-only, parameterized, bounded, and limited to explicitly selected tables and columns.
3. Use synthetic data for examples and repros. Never add connection strings, credentials, database dumps, or personal data.
4. Run `dotnet restore server/SqlEye.Server.csproj --configfile NuGet.Config`, then `dotnet build server/SqlEye.Server.csproj --configuration Release --no-restore` before opening a pull request.
5. Describe security or privacy implications in the pull request.

For vulnerabilities, follow [SECURITY.md](SECURITY.md) instead of opening a public issue.
