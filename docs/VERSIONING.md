# Development release boundary

This branch prepares the Avalonia development environment; it does not publish a replacement for the Python application. The existing release number `2.5.0` is retained in `Directory.Build.props` as a baseline, not incremented for this setup. There is no installer or release workflow on this branch yet.

Before distributing Avalonia builds, define the supported user workflow, project compatibility and package identity. Preserve owner data and use SemVer for the delivered behavior. Incompatible document/workflow changes require a deliberate version decision. Add tests and a Windows installer path before claiming a production release.

Historical version policy, Git-derived build numbering and release evidence remain available at `09fb9e9a:docs/VERSIONING.md`. Future packaging work must carry forward that identity consistently or document an explicit replacement.
