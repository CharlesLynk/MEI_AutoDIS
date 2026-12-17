# Signing certificate

Notes for `scripts\Build-And-Install.ps1`. Moved from section 8 of the old rules archive (`git show fc6d7a2:reference/AGENTS-history-to-2026-11-30.md`); checked against the script on 2026-12-16.

- The Mbroh key is `\\FS01\Public\IT\Internal Software\AutoDIS\MbrohDrawingIndexCreator.Package_TemporaryKey.pfx` (the script's `-KeyFile` default). It has no password. The script uses the UNC path because mapped drives (`P:`) are not visible to an elevated PowerShell window.
- Key files never go into the repository (`*.pfx`, `*.p12`, `*.pvk`, `*.snk` are in `.gitignore`).
- If the key is missing or expired, the script offers to sign as the current user with a personal self-signed certificate (`-SelfSign` forces it). Its public part is exported to `%LOCALAPPDATA%\AutoDIS\personal-signing.cer`.
- A signing certificate that is not trusted on the machine makes the install fail (0x800B0109). The script checks first and stops with the command to run once in an admin PowerShell window: `Import-Certificate` of the `.cer` into `Cert:\LocalMachine\TrustedPeople`. For the Mbroh key that file is `reference\MbrohDrawingIndexCreator.Package_1.3.4.0_Test\MbrohDrawingIndexCreator.Package_1.3.4.0_x64.cer`.
