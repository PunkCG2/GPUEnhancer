# Security policy

## Supported versions

Only the latest release is supported. At the moment that is the 1.1.x line. Older versions do not get fixes. Update to the latest release before you report a problem.

## Reporting a vulnerability

Do not open a public issue for a security problem.

Report it privately:

1. Open the repository on GitHub.
2. Go to the **Security** tab.
3. Click **Report a vulnerability**.

Private vulnerability reporting is enabled for this repository.

Include:

- The GPU Enhancer version and how you got it (release zip or built from source).
- Windows version and NVIDIA driver version.
- The steps to reproduce the problem.
- What an attacker could do, and what you expect to happen.
- A proof of concept or sample file, if you have one. Do not attach personal media.

## What to expect

The project has a single maintainer and no fixed response time. The maintainer answers as soon as possible.

## Security design notes

- The first-run setup downloads .NET and FFmpeg. Each download has a pinned size and hash.
- The app only loads DLLs from its own folder.
- NVIDIA files are not bundled in the source. The Optical Flow FRUC libraries are not part of the package and must come from NVIDIA.
