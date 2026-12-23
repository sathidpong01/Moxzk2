# Branch-local skills

Installed for this branch only. Other projects and user-wide skills are unchanged. Skills are guidance; project requirements and pinned package versions take precedence.

## Avalonia

- Source: https://github.com/wieslawsoltes/development-plugin-for-avalonia
- Revision: `95cccf7118f42d9e7fbd479ccedeb3b012f4d421`
- License: MIT, retained in `references/LICENSE`.
- Installed: bootstrap/lifetime, bindings/XAML, design systems, rendering/graphics, input/commands, styling/resources, threading/dispatcher, testing/diagnostics/performance, layout/virtualization, controls/windowing, views/templating, accessibility/validation and platform services.
- Shared references remain at `.agents/references` because installed skills resolve `../../references`.
- The upstream default targets 11.3.12. This project targets 12.1.5; verify APIs against the installed packages and current official documentation. Avalonia 12 migration/API references are retained to explain differences.
- Migration skills for HTML, WPF, WinForms and WinUI were not installed. Their dedicated reference chapters are excluded.

## .NET

- Source: https://github.com/dotnet/skills
- Revision: `9837da685079d576feb27f9dd4f87631d3d94107`
- License: MIT, retained in `licenses/dotnet-skills-LICENSE.txt`.
- Installed: `csharp-expert`, `analyzing-dotnet-performance`, including their bundled references.

Both sources were installed using the Codex skill-installer helper with explicit revisions and a branch-local destination. Refresh deliberately and keep referenced documents together. Skills become discoverable on the next turn in a chat whose workspace is this worktree.
