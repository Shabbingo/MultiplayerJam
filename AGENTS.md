# MultiplayerJam project guidance

- Treat this repository as a Unity project for all development, debugging, design, testing, build, graphics, UI, physics, networking, and performance work.
- Use the installed Unity plugin and begin with the `unity:using-unity` skill for every Unity-related request, including advice questions, before answering or making changes.
- When work requires inspecting, running, testing, or controlling the project in the Editor, prefer the Unity plugin's Editor-aware workflow and the available Unity application.

## 0. Mandatory Unity Development Requirements

1. Use the installed official Unity Skills package as the primary source of Unity-specific development instructions.
2. Use Unity CLI as the primary interface for Unity Editor operations.
3. Use Unity Pipeline commands for interacting with the live Editor whenever appropriate.
4. Never assume Unity APIs, CLI commands, package capabilities, or Editor behavior without checking the documentation applicable to this project's Unity version.
5. Consult the relevant Unity Skills documentation and command references before performing specialised Unity operations.
6. Prefer live Editor operations over directly modifying serialized Unity scene, prefab, or asset files.
7. Do not substitute MCP or unrelated automation tools for the Unity CLI when direct CLI access is available.