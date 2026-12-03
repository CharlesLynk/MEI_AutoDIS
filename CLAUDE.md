# AutoDIS: Claude Code pointer

All rules are in `AGENTS.md`, imported below. This file holds only Claude Code mechanics; do not add rules here (`AGENTS.md`, "Precedence").

@AGENTS.md

Claude Code mechanics:

- Claude Code reads `CLAUDE.md`; the import above loads `AGENTS.md`. A subfolder with its own `AGENTS.md` gets a `CLAUDE.md` beside it that
  imports it. If a subfolder has an `AGENTS.md` but no `CLAUDE.md`, read the `AGENTS.md` yourself before changing files there and tell the
  user the pointer is missing.
- Only Claude models are available. The master is the model the user selected for the session; the only worker is Claude Haiku 5.5 (Agent
  tool `model: haiku`, set on every launch); escalation to Claude Fable 5.2 is the user switching the session's model (bootstrap 15.1 and
  `AgentSelectionGuide.md` in `My_Scripts_Apps`).
