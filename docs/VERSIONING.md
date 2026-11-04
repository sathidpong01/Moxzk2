# Development release boundary

This branch prepares the Avalonia development environment; it does not publish a replacement for the Python application. The existing release number `2.5.0` is retained in `Directory.Build.props` as a baseline, not incremented for this setup. There is no installer or release workflow on this branch yet.

Before distributing Avalonia builds, define the supported user workflow, new project format and package identity. The owner waived compatibility with Python projects and settings. Use SemVer for the new application's delivered behavior, with reliable saves and tests for its own format. Add a Windows installer path before claiming a production release.

Historical version policy and release evidence remain available at `09fb9e9a:docs/VERSIONING.md` for reference. Decide the Avalonia release identity explicitly when packaging is implemented; the historical project format is not a release constraint.
