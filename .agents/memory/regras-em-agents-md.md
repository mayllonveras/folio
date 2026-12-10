---
name: regras-em-agents-md
description: Regras do projeto ficam no AGENTS.md (não no CLAUDE.md); memória compartilhada fica em .agents/memory
type: feedback
---

O usuário quer trabalhar com vários agentes de IA (Claude Code, Antigravity etc.).
Regras do projeto vão em `AGENTS.md`. O `CLAUDE.md` contém só `@AGENTS.md`, porque o
Claude Code não lê `AGENTS.md` sozinho. A memória compartilhada fica em
`.agents/memory/`, dentro do repositório.

**Por quê:** evitar regras duplicadas e divergentes entre ferramentas, e permitir que
todos os agentes enxerguem as mesmas decisões.
**Como aplicar:** nunca acrescente regras ao `CLAUDE.md`. Salve fatos do projeto em
`.agents/memory/` e não só na memória privada da ferramenta. Decidido em 2026-12-10.

Relacionado: [[projeto-nome-folio]].
