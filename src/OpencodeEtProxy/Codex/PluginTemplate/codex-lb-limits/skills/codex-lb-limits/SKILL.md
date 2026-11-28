---
name: codex-lb-limits
description: Show current codex-lb API key usage and remaining limits in Codex on explicit user request.
---

# codex-lb limits

When the user invokes this plugin or asks for codex-lb usage or remaining limits, run the bundled `scripts/limits.ps1` once with PowerShell (`powershell -NoProfile -ExecutionPolicy Bypass -File <script path>`). Resolve the script relative to this skill file: `../../scripts/limits.ps1`. The script calls the bundled executable, reads the existing Codex key locally, and makes one read-only usage request. It does not require the original installer or a persistent process.

Show only the concise script result: the percentage of the personal limit used and the reset date and time in the computer's local time zone. Do not add request counts, token counts, costs, upstream pools, or technical explanations. If the command fails, report its error without claiming that limits are unlimited. Never print or ask the user to paste an API key into the chat. Do not run installation, repair, or model inference from this skill.
