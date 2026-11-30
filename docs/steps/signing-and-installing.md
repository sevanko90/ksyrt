# Signing and installing, before the first server release

Part of the Ksyrt plan ([plan.md](../plan.md)). The server itself is described in
[design.md](../design.md), "The MCP server".

The install an agent runs is one line in a terminal (below), and a file downloaded from a shell is
not quarantined on macOS (`curl` and `gh release download` set no `com.apple.quarantine`) and has
no Mark of the Web on Windows (`Invoke-WebRequest` writes no `Zone.Identifier`), so neither
Gatekeeper nor SmartScreen looks at it. Signing is for the other ways in - a browser download, a
client that unpacks a bundle - and for trust. No `.app` and no `.pkg`: the binary is the whole
product.

### macOS signing


The osx binaries are ad-hoc signed today (`codesign -dv` says `Signature=adhoc`), so a downloaded
one is refused by Gatekeeper until its quarantine flag is removed. Argonaut already signs and notarises 
with the same Developer ID; this follows its `publish.yml` and `scripts/package-macos.sh`, minus what a 
bare command-line binary does not need (no `.app`, no Velopack, no installer certificate).

1. **Secrets on this repository.** ksyrt has none. Set `MACOS_CERT_P12`, `MACOS_CERT_PASSWORD`,
   `NOTARY_KEY_P8`, `NOTARY_KEY_ID` and `NOTARY_ISSUER_ID` with `gh secret set -R
   sevanko90/ksyrt`, from the same local `.p12` and `.p8` as Argonaut's (GitHub never gives a
   secret's value back). The installer certificate is not needed. Argonaut's planned renewal script
   (`docs/signing-renewal-plan.md` there) then sets both repositories' secrets.
2. **Entitlements**, `Ksyrt.Mcp/entitlements.plist`: `com.apple.security.cs.allow-jit` and
   `com.apple.security.cs.allow-unsigned-executable-memory`, which CoreCLR needs under the hardened
   runtime. Not `disable-library-validation`: the single-file publish has no separate native
   libraries (the publish folder holds only `ksyrt-mcp`), so check that still holds when it is added.
3. **Sign in the `server` job, osx RIDs only, on a tag or `workflow_dispatch`** (secrets are not
   given to pull requests from forks, and notarising every PR is slow). Import the certificate
   into a temporary keychain exactly as Argonaut's "Import signing certs + notary credentials"
   step does (and delete it in an `always()` step), store the notary key with `xcrun notarytool
   store-credentials ksyrt-notary`, then:
   `codesign --force --timestamp --options runtime --entitlements Ksyrt.Mcp/entitlements.plist
   --sign "Developer ID Application: Marc Evans (5S97A7W8W5)" publish/ksyrt-mcp`.
   Re-signing a .NET single-file bundle after it is built is supported (the bundler leaves room
   for the signature); `codesign --verify --strict -vv` and `codesign -dv` (flags show `runtime`,
   Authority the Developer ID) check it.
4. **Test after signing, not before**: the order becomes publish, sign, run the `Published` tests.
   The hardened runtime is what would kill a binary missing an entitlement, and only the signed
   binary has it.
5. **Notarise**: `notarytool` does not take a bare Mach-O, so `ditto -c -k --keepParent` it into
   a zip, `xcrun notarytool submit ksyrt-mcp.zip --keychain-profile ksyrt-notary --wait`, and fail
   the job unless it says `Accepted` (on failure print `notarytool log`). A bare binary cannot be
   stapled, so Gatekeeper finds the ticket online the first time a quarantined copy runs - once,
   and only for a copy that came through a browser or a client that quarantines what it unpacks.
   The MCP install scripts' copies are never quarantined.
6. **Release** the notarised binary as before, and add `osx-x64` to the matrix (Intel Macs; it
   cross-publishes on the macOS runner, which also signs it). Drop the README's `xattr`
   workaround once it ships.
7. **Verify by hand once**: download the release asset in a browser (so it is quarantined), run it
   from a terminal and from an MCP client, and check `spctl --assess -vv --type install` on the zip.

### Windows

Argonaut does not sign for Windows, so there is nothing to copy. An unsigned `.exe` from a browser
gets SmartScreen's "Windows protected your PC" (More info, Run anyway); from the MCP install script it
gets nothing. Signing is optional for the first release: Azure Trusted Signing is the cheap route
(a monthly fee, no hardware token; `signtool` or the `azure/trusted-signing-action` in the
`server` job on the Windows RIDs, after publish and before the `Published` tests), and
SmartScreen's warning fades as the signed binary gains reputation. Decide before the MCP Bundle
(below) ships, since that is the browser-free path where an unsigned binary would still be noticed.

### Installing: one line, from the repository

The release publishes `SHA256SUMS` (one `sha256sum` line per binary, made in the release job from
the downloaded artifacts) beside the binaries, and two scripts at the repository's root install
the MCP server - only `ksyrt-mcp`, not the library, which is a NuGet package - from the latest
release, or the version given:

- **`install-mcp.sh`** (macOS, Linux; POSIX `sh`, needs `curl` or `wget`):
  `curl -fsSL https://raw.githubusercontent.com/sevanko90/ksyrt/main/install-mcp.sh | sh`.
  Finds the platform from `uname -s`/`uname -m` (osx-arm64, osx-x64, linux-x64, linux-arm64;
  anything else is a clear error naming the release page), downloads the binary and `SHA256SUMS`
  from the release, checks the hash (`shasum -a 256` on macOS, `sha256sum` on Linux) and stops on a
  mismatch, installs to `${KSYRT_MCP_INSTALL_DIR:-$HOME/.local/bin}/ksyrt-mcp` with no `sudo`, says
  if that folder is not on `PATH`, and runs `ksyrt-mcp --version` to prove it starts.
- **`install-mcp.ps1`** (Windows PowerShell 5.1 and PowerShell 7):
  `irm https://raw.githubusercontent.com/sevanko90/ksyrt/main/install-mcp.ps1 | iex`.
  Picks win-x64 or win-arm64 from `RuntimeInformation.OSArchitecture`, downloads with
  `Invoke-WebRequest` (so no Mark of the Web), checks the hash with `Get-FileHash`, installs to
  `$env:LOCALAPPDATA\Programs\ksyrt-mcp\ksyrt-mcp.exe`, adds that folder to the user's `PATH`
  (user scope, no administrator) if it is missing, and runs `--version`.
- Both take a version (`sh -s -- --version 0.2.0`, `-Version 0.2.0`) and a `--add-claude` /
  `-AddClaude` switch that runs `claude mcp add ksyrt -- <installed path>` when `claude` is on
  `PATH`; without it they print that line and the JSON form for other clients. Running either
  again upgrades in place. Neither needs .NET.
- `ksyrt-mcp --version` is added for them (prints the version, exits 0).
- **Tests**: a CI job on each OS runs its script against the release a tag just made (after the
  release job), installs into a temporary folder, and runs `--version`; and a run with a tampered
  `SHA256SUMS` must fail. The scripts are linted (`shellcheck`, `PSScriptAnalyzer`).
- The README's "Use it from an AI" leads with the two lines, then the manual download.

### Finding it: the MCP Registry and an MCP Bundle

- **MCP Registry**: a `server.json` at the root, named `io.github.sevanko90/ksyrt` (GitHub
  verification), published with `mcp-publisher` from the release job once the binaries are up, so
  clients that browse the registry can find and install it. Check the registry's current package
  types when doing this: an MCP Bundle per platform, pointing at the release asset with its sha256,
  is the fit for a native binary.
- **MCP Bundle** (`.mcpb`, Claude Desktop's one-click install): a `manifest.json` declaring the
  binary as the server's command per platform, packed with the `mcpb` CLI in the release job, one
  per platform or one holding all of them. This is the path where signing shows, so it ships after
  macOS signing, and after the Windows decision.
- **Later, if asked for**: a Homebrew tap (`brew install sevanko90/tap/ksyrt-mcp`) for upgrades
  with everything else; another repository to keep, so not by default.
