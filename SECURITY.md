# Security policy

## Reporting a vulnerability

Please report security issues privately through [GitHub Security Advisories](https://github.com/rigvet/rigvet/security/advisories/new). Don't open a public issue. You should get a reply within a week.

## Supported versions

Only the latest release is supported. Rigvet is pre-1.0, so expect breaking changes between minor versions.

## What Rigvet does to your system

**Rigvet is currently read-only (v0.2).** It queries hardware information (CIM/WMI, Windows device I/O controls, and `smartctl` if installed) and never writes to disks other than its own `settings.json` and the report files you export.

The app runs as a normal user. Some data (SMART health, other users' network ports) needs administrator rights; Rigvet then offers to restart itself elevated through the standard UAC prompt.

### Later versions: destructive tools

Format, flash, disk benchmark and cache cleanup write to disks. They will ship only after the safety layer passes its tests on virtual disks. The safety rules are:

- The system and boot disks are never offered as targets. There is no override.
- Only removable media are shown by default; internal disks and disks over 2 TB need an "advanced" toggle.
- A disk is identified by number, serial and size, and all three are re-checked immediately before the first write.
- You confirm by typing the drive's size or label, followed by a 3-second countdown you can cancel.
- Every volume on the disk is locked and dismounted first, and the write aborts if locking fails.
- Flashing verifies by reading the image back and comparing SHA-256.
- Destructive steps run in a separate elevated helper with a fixed command list. It repeats these checks itself and writes a local audit log.
- Cleanup deletes only items from a plan you reviewed, on an allow-list of paths, never follows symlinks or junctions, and never touches the registry.
