# Titania working agreements

## Unity workflow

- Never manually create or edit Unity `.meta` files. Let Unity generate and manage them.
- Use `unity.exe` for compilation, tests, builds, and further Unity validation.
- Read `.agents/unity-cli-project.md` before running Unity validation or connected-editor commands.
- `unity.exe pipeline list` reports Editor instances and Pipeline package status. Use `unity.exe list` or `unity.exe command` to discover the Editor tools available to this project.
- Keep `.agents/unity-cli-project.md` current when the project configuration or observed Unity CLI capabilities change.
