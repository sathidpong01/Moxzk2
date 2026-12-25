# Branch-local skills

Installed for this branch only. Other projects and user-wide skills are unchanged. Skills are guidance; project requirements and pinned package versions take precedence.

## Avalonia

- Source: https://github.com/linuxdevel/Avalonia-skills
- Revision: `fe2ab35273dccb7e81da0e0bb3c4cd02d0a16c84`
- License: MIT, retained in `skills/avalonia/LICENSE`.
- Installed: single entrypoint `avalonia` (`skills/avalonia/SKILL.md`) with curated subskills for Windows desktop development (`versions`, `xaml`, `layout`, `styling`, `data-binding`, `data-templates`, `controls`, `custom-controls`, `graphics-animation`, `interop-rendering`, `input-interaction`, `events`, `property-system`, `services`, `app-development`, `testing`, `threading`, `performance`).
- Excluded: `avalonia-pro-max` (overlaps/conflicts with `docs/UI_BASELINE.md` and Semi Dark), `avalonia-mobile`, `avalonia-wpf-migration`, `avalonia-mvvm`, and `avalonia-deployment`.
- Upstream covers Avalonia 11.3, 12.0, and 12.1 (up to 12.1.4); this project targets 12.1.5 and `Semi.Avalonia 12.1.0.2`, so verify exact APIs against installed packages and source.

## .NET

- Source: https://github.com/dotnet/skills
- Revision: `9837da685079d576feb27f9dd4f87631d3d94107`
- License: MIT, retained in `licenses/dotnet-skills-LICENSE.txt`.
- Installed: `analyzing-dotnet-performance`, including its bundled references.

Skills are pinned branch-local revisions refreshed deliberately. Keep referenced documents together; changes take effect on the next turn in a chat whose workspace is this worktree.
