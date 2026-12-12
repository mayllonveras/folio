---
name: abrir-como-software-livre
description: Quillio é software livre (MIT, decidido em 2026-12-11); arquivos de contribuição e o que ainda falta
type: project
---

Em 2026-12-11 o usuário decidiu abrir o Quillio para colaboração como software livre, sob a **licença MIT**, e
pediu os arquivos de contribuição: `LICENSE`, `THIRD-PARTY-NOTICES.md` (+ `licenses/PDFium-LICENSE.txt`, copiado do
pacote Docnet.Core 2.6.0), `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md` (Contributor Covenant 2.1 resumido),
`SECURITY.md` (relato privado pelo GitHub) e modelos de issue e PR em `.github/`. O repositório já era público.
Ainda falta: CI (#33), empacotar os avisos de terceiros junto com o app (#35) e marcar issues `good first issue`.

**Por quê:** colaboradores externos (humanos ou com seus próprios agentes) precisam de regras escritas para
contribuir sem depender de conversa com o dono.
**Como aplicar:** dependências novas precisam ser compatíveis com a MIT (evite AGPL/GPL, ver [[stack-proposta]])
e entram no `THIRD-PARTY-NOTICES.md`. O `AGENTS.md` já serve de guia para agentes
de colaboradores; mantenha-o em português e coerente com o `CONTRIBUTING.md`.

Relacionado: [[arquitetura-para-ia]], [[roteiro-nas-issues]].
