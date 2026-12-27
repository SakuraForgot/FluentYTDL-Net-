# Contributing to FluentYTDL

Bug reports, documentation fixes, translations, tests, and focused code changes are welcome.

By participating, you agree to follow the [Code of Conduct](CODE_OF_CONDUCT.md). Do not include cookies, account data, API tokens, private URLs, or unredacted logs in issues or pull requests. Security vulnerabilities must use the private process in [SECURITY.md](SECURITY.md).

## Development

Windows, the .NET SDK version in `global.json`, and Node.js are required. See [README.md](README.md) for the commands.

- Read [AGENTS.md](AGENTS.md) and [docs/README.md](docs/README.md) before changing the architecture.
- Do not commit downloaded binaries, cookies, logs, or build output. Everything generated belongs in `out/`.
- Do not add a dependency without updating [licenses/README.md](licenses/README.md).
- Run `scripts/run-tests.ps1` before opening a pull request.

## Pull requests

- Keep each pull request focused on one problem.
- Explain the user-visible behavior and the root cause of a fix.
- Add or update tests for behavior changes.
- Include screenshots for UI changes and redact personal data.

Contributions are licensed under the repository's [GNU GPL v3.0](LICENSE). Trademark and academic-integrity documents describe attribution and branding expectations but do not replace the source-code license.
